using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Randomizer.Core.Updates;

public sealed class GitHubUpdateClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly TimeSpan? _timeout;
    private const int MetadataLimit = 1024 * 1024;

    public GitHubUpdateClient() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxResponseHeadersLength = 64
    }) { }

    internal GitHubUpdateClient(HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Randomizer-Update/1.0");
        _timeout = timeout;
    }

    public static string NormalizeRepository(string input)
    {
        const string prefix = "https://github.com/";
        string repo = input?.Trim() ?? "";
        if (repo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) repo = repo[prefix.Length..];
        if (repo.EndsWith('/')) repo = repo[..^1];
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];
        if (repo.Length > 140 || repo.Split('/') is not [string owner, string name] ||
            !Regex.IsMatch(owner, @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?\z") ||
            owner.Contains("--", StringComparison.Ordinal) || name.All(c => c == '.') ||
            !Regex.IsMatch(name, @"\A[A-Za-z0-9._-]{1,100}\z"))
            throw new ArgumentException("Укажите открытый репозиторий в формате автор/проект или https://github.com/автор/проект.");
        return repo;
    }

    public Task<UpdateRelease?> CheckAsync(string repository, Version currentVersion,
        CancellationToken cancellationToken = default)
    {
        string repo = NormalizeRepository(repository);
        ArgumentNullException.ThrowIfNull(currentVersion);
        return WithTimeout(async token =>
        {
            using var buffer = new MemoryStream();
            var api = new Uri($"https://api.github.com/repos/{repo}/releases/latest");
            await Download(api, buffer, MetadataLimit, null, null, token).ConfigureAwait(false);
            return UpdateRelease.Parse(buffer.ToArray(), repo, currentVersion);
        }, TimeSpan.FromSeconds(20), cancellationToken);
    }

    // Пульт вызывает этот метод только после отдельного подтверждения загрузки.
    public Task<StagedUpdate> StageAsync(UpdateRelease release, string applicationDirectory,
        CancellationToken cancellationToken = default, IProgress<long>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        string root = Path.GetFullPath(applicationDirectory);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("Не найдена папка программы.");
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Для обновления откройте программу из обычной папки, без ссылки.");
        return WithTimeout(async token =>
        {
            using var checksum = new MemoryStream();
            var manifest = release.Checksum;
            await Download(manifest.Url, checksum, manifest.Size, manifest, null, token).ConfigureAwait(false);
            string expected = ParseChecksum(checksum.ToArray(), release.Archive.Name);
            CheckHash(expected, release.Archive.Digest);
            token.ThrowIfCancellationRequested();

            string folder = Path.Combine(root, ".randomizer-update-" + Guid.NewGuid().ToString("N"));
            if (Path.Exists(folder)) throw new IOException("Папка подготовки обновления уже занята.");
            Directory.CreateDirectory(folder);
            try
            {
                if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Папка подготовки обновления не должна быть ссылкой.");
                await using var zip = new FileStream(Path.Combine(folder, "package.tmp"), FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                string sha = await Download(release.Archive.Url, zip, release.ArchiveSize, release.Archive,
                    progress, token).ConfigureAwait(false);
                CheckHash(sha, expected);
                var hashes = await UpdateArchive.ExtractAsync(zip, folder, release.Archive.Name, token)
                    .ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new StagedUpdate(folder, hashes);
            }
            catch
            {
                UpdateArchive.Discard(folder);
                throw;
            }
        }, TimeSpan.FromMinutes(5), cancellationToken);
    }

    private static string ParseChecksum(byte[] bytes, string name)
    {
        string line = Encoding.ASCII.GetString(bytes);
        if (line.EndsWith("\r\n", StringComparison.Ordinal)) line = line[..^2];
        else if (line.EndsWith('\n')) line = line[..^1];
        if (line.Length != 66 + name.Length || line[64..] != "  " + name || !line[..64].All(Uri.IsHexDigit))
            throw new InvalidDataException("Файл SHA-256 имеет неверный формат или относится к другому архиву.");
        return line[..64];
    }

    private static void CheckHash(string actual, string? expected)
    {
        if (expected != null && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма SHA-256 не совпадает. Установка отменена.");
    }

    private async Task<T> WithTimeout<T>(Func<CancellationToken, Task<T>> action, TimeSpan limit,
        CancellationToken cancellationToken)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(_timeout ?? limit);
        try
        {
            source.Token.ThrowIfCancellationRequested();
            return await action(source.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Превышено время ожидания GitHub. Повторите попытку позже.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new IOException("Не удалось подключиться к GitHub. Проверьте подключение к интернету.", ex);
        }
    }

    private async Task<string> Download(Uri uri, Stream destination, long limit, UpdateRelease.Asset? asset,
        IProgress<long>? progress, CancellationToken token)
    {
        using var response = await OpenResponse(uri, asset == null, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length &&
            (length > limit || asset != null && length != asset.Size))
            throw new InvalidDataException("Размер файла GitHub не соответствует ожидаемому.");

        await using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] chunk = new byte[65536];
        long received = 0;
        long reported = 0;
        int count;
        while ((count = await body.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            received += count;
            if (received > limit) throw new InvalidDataException("Превышен допустимый размер загрузки.");
            hash.AppendData(chunk, 0, count);
            await destination.WriteAsync(chunk.AsMemory(0, count), token).ConfigureAwait(false);
            if (received == limit || received - reported >= 256 * 1024)
            {
                progress?.Report(received);
                reported = received;
            }
        }
        if (asset != null && received != asset.Size)
            throw new InvalidDataException("Загрузка файла прервалась. Повторите попытку.");
        string sha = Convert.ToHexString(hash.GetHashAndReset());
        CheckHash(sha, asset?.Digest);
        return sha;
    }

    private async Task<HttpResponseMessage> OpenResponse(Uri uri, bool metadata, CancellationToken token)
    {
        for (int hop = 0; hop <= 3; hop++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (metadata)
            {
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
            }
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (metadata || response.Headers.Location is not { IsAbsoluteUri: true } target ||
                        target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort ||
                        target.UserInfo.Length != 0 || target.Fragment.Length != 0 ||
                        target.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or
                            "github-releases.githubusercontent.com"))
                        throw new InvalidDataException("GitHub перенаправил запрос на недопустимый адрес.");
                    uri = target;
                    continue;
                }
                throw new IOException(response.StatusCode switch
                {
                    HttpStatusCode.NotFound when metadata => "Репозиторий не найден или в нём нет открытого стабильного выпуска.",
                    HttpStatusCode.NotFound => "Файл выпуска не найден. Проверьте обновления заново.",
                    HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests =>
                        "GitHub ограничил доступ. Проверьте открытость репозитория и повторите попытку позже.",
                    _ => $"GitHub вернул ошибку HTTP {(int)response.StatusCode}. Повторите попытку позже."
                });
            }
        }
        throw new InvalidDataException("Слишком много перенаправлений при загрузке с GitHub.");
    }

    public void Dispose() => _http.Dispose();
}
