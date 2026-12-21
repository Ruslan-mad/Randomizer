using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Core.Tests;

internal sealed class UpdateTestServer : HttpMessageHandler
{
    internal const string Repository = "owner/Randomizer";
    internal const string Api = "https://api.github.com/repos/" + Repository + "/releases/latest";
    internal const string Cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/unit?signature=ok";
    internal const string DefaultPrefix = "Randomizer-1.2.3-win-x64";
    internal static readonly string[] Names = ["Randomizer.exe", "Инструкция.txt", "Лицензии.txt"];

    public string ArchiveName { get; }
    public string Url { get; }
    public List<string> Calls { get; } = [];
    public JsonObject Json { get; }
    public JsonArray Assets => Json["assets"]!.AsArray();
    public byte[] Archive { get; set; }
    public byte[] Checksum { get; set; }
    public Func<string, HttpResponseMessage?>? Respond { get; set; }
    public bool Hang { get; set; }

    public UpdateTestServer(byte[]? zip = null, byte[]? sha = null, string version = "1.2.3")
    {
        ArchiveName = $"Randomizer-{version}-win-x64.zip";
        Url = $"https://github.com/{Repository}/releases/download/v{version}/{ArchiveName}";
        Archive = zip ?? CreateZip();
        Checksum = sha ?? Encoding.ASCII.GetBytes($"{Hash(Archive).ToLowerInvariant()}  {ArchiveName}\r\n");
        Json = new JsonObject
        {
            ["tag_name"] = "v" + version,
            ["draft"] = false,
            ["prerelease"] = false,
            ["body"] = "Описание выпуска",
            ["published_at"] = "2026-03-20T12:15:00Z",
            ["assets"] = new JsonArray(Asset(ArchiveName, Url, Archive), Asset(ArchiveName + ".sha256", Url + ".sha256", Checksum))
        };
    }

    private static JsonObject Asset(string name, string url, byte[] value) => new()
    {
        ["name"] = name,
        ["state"] = "uploaded",
        ["browser_download_url"] = url,
        ["size"] = value.Length,
        ["digest"] = "sha256:" + Hash(value).ToLowerInvariant()
    };

    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static byte[] CreateZip(string? first = null, bool extra = false, bool symlink = false, bool large = false)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            foreach (var name in Names)
            {
                var path = name == Names[0] && first != null ? first : $"{DefaultPrefix}/{name}";
                var entry = zip.CreateEntry(path);
                if (symlink) entry.ExternalAttributes = unchecked((int)0xA1FF0000);
                using var output = entry.Open();
                if (large && name == Names[1]) output.Write(new byte[8 * 1024 * 1024]);
                output.Write(Encoding.UTF8.GetBytes("Файл " + name));
            }
            if (extra) zip.CreateEntry($"{DefaultPrefix}/Data/settings.json");
        }
        return buffer.ToArray();
    }

    internal static HttpResponseMessage Redirect(string target)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(target, UriKind.RelativeOrAbsolute);
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        string url = request.RequestUri!.AbsoluteUri;
        Calls.Add(url);
        if (request.Method != HttpMethod.Get || request.Headers.UserAgent.Count == 0)
            throw new InvalidOperationException("Unexpected HTTP request.");
        if (Hang) await Task.Delay(Timeout.Infinite, token);
        if (Respond?.Invoke(url) is { } custom) return custom;
        if (url == Api) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json.ToJsonString()) };
        if (url == Url) return Redirect(Cdn);
        byte[] bytes = url == Cdn ? Archive : url == Url + ".sha256" ? Checksum
            : throw new InvalidOperationException("Unexpected URL: " + url);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }
}
