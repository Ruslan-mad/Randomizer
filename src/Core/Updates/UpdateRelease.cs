using System.Text.Json;
using System.Text.RegularExpressions;

namespace Randomizer.Core.Updates;

public sealed class UpdateRelease
{
    internal sealed record Asset(string Name, Uri Url, long Size, string? Digest);

    public string Repository { get; }
    public Version Version { get; }
    public string Tag => "v" + Version;
    public string Notes { get; }
    public Uri ReleaseUrl => new($"https://github.com/{Repository}/releases/tag/{Tag}");
    public long ArchiveSize => Archive.Size;
    public DateTimeOffset? PublishedAt { get; }
    internal Asset Archive { get; }
    internal Asset Checksum { get; }

    private UpdateRelease(string repository, Version version, string notes, DateTimeOffset? publishedAt,
        Asset archive, Asset checksum)
    {
        Repository = repository;
        Version = version;
        Notes = notes;
        PublishedAt = publishedAt;
        Archive = archive;
        Checksum = checksum;
    }

    private sealed record ReleaseJson(string? TagName, bool? Draft, bool? Prerelease, string? Body,
        DateTimeOffset? PublishedAt, AssetJson?[]? Assets);
    private sealed record AssetJson(string? Name, string? BrowserDownloadUrl, long Size, string? Digest, string? State);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        MaxDepth = 32
    };

    internal static UpdateRelease? Parse(ReadOnlySpan<byte> json, string repository, Version current)
    {
        ReleaseJson? release;
        try { release = JsonSerializer.Deserialize<ReleaseJson>(json, JsonOptions); }
        catch (JsonException ex) { throw new InvalidDataException("Сведения о выпуске GitHub повреждены.", ex); }
        if (release?.Draft == null || release.Prerelease == null || release.TagName == null)
            throw new InvalidDataException("GitHub вернул неполные сведения о выпуске.");
        if (release.Draft.Value || release.Prerelease.Value) return null;
        string tag = release.TagName;
        if (!Regex.IsMatch(tag, @"\Av(?:0|[1-9][0-9]{0,9})\.(?:0|[1-9][0-9]{0,9})\.(?:0|[1-9][0-9]{0,9})\z") ||
            !Version.TryParse(tag.AsSpan(1), out var version))
            throw new InvalidDataException("Ожидался тег стабильного выпуска вида v1.2.3.");
        if (version <= new Version(current.Major, current.Minor, Math.Max(current.Build, 0))) return null;

        string zip = $"Randomizer-{version}-win-x64.zip";
        Asset AssetFor(string file, long limit)
        {
            var matches = release.Assets?.Where(a => a?.Name == file).ToArray();
            if (matches is not [AssetJson item] || item.State != "uploaded")
                throw new InvalidDataException($"В выпуске {tag} нужен один готовый файл «{file}».");
            if (item.Size <= 0 || item.Size > limit)
                throw new InvalidDataException($"Недопустимый размер файла «{file}».");
            string prefix = $"https://github.com/{repository}/";
            string suffix = $"releases/download/{tag}/{file}";
            string? url = item.BrowserDownloadUrl;
            if (url == null || !url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || url[prefix.Length..] != suffix)
                throw new InvalidDataException($"Ссылка на «{file}» не соответствует выбранному репозиторию и выпуску.");
            if (item.Digest is { } digest && !Regex.IsMatch(digest, @"\Asha256:[a-fA-F0-9]{64}\z"))
                throw new InvalidDataException($"Неверная контрольная сумма GitHub для «{file}».");
            return new(file, new Uri(prefix + suffix), item.Size, item.Digest?[7..]);
        }

        return new(repository, version, release.Body?.Trim() ?? "", release.PublishedAt,
            AssetFor(zip, 256L * 1024 * 1024), AssetFor(zip + ".sha256", 512));
    }
}

public sealed record StagedUpdate(string DirectoryPath, IReadOnlyDictionary<string, string> Hashes);
