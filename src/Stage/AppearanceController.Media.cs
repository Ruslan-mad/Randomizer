using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Randomizer.Stage;

public sealed partial class AppearanceController
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimes
    {
        public long Creation, Access, Write, Change;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentifier
    {
        public ulong Volume, Low, High;
    }

    private readonly record struct MediaStamp(long Length, long Write, long Change, ulong Volume, ulong Low, ulong High);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFileTimes(SafeFileHandle file, int infoClass, out FileTimes times, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFileId(SafeFileHandle file, int infoClass, out FileIdentifier id, uint size);
    private readonly Dictionary<(string Source, string Destination), (MediaStamp Source, MediaStamp Destination)> _verifiedMedia = [];
    private static readonly char[] PathSeparators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    public IReadOnlyList<string> ReferencedMedia()
    {
        IEnumerable<string> paths = MediaPaths(CurrentDesign);
        if (_selectedSnapshot is { } snapshot) paths = paths.Concat(MediaPaths(snapshot.Design));
        return paths.Select(path =>
        {
            string relative = Path.GetRelativePath(DataPath, Resolve(path));
            if (!relative.StartsWith("Media" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Файл оформления находится вне папки Media проекта.");
            return relative;
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IEnumerable<string> MediaPaths(ThemeDesign design)
    {
        if (design.Style is { Background: Backdrop.Image or Backdrop.Video, File: { Length: > 0 } background })
            yield return background;
        foreach (var scene in Scenes)
            foreach (var layer in design.Scene(scene).Layers)
                if (layer is { Kind: "Logo", Text.Length: > 0 }) yield return layer.Text;
    }

    private static string ResolveOwnedFile(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':') ||
            relative.Split(PathSeparators).Any(part => part.Length == 0 || part is "." or ".."))
            throw new InvalidDataException("Путь к файлу за пределами проекта или библиотеки.");
        string basePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string path = Path.GetFullPath(relative, basePath);
        if (!path.StartsWith(Path.EndsInDirectorySeparator(basePath) ? basePath : basePath + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь к файлу за пределами проекта или библиотеки.");
        RejectReparsePoint(basePath);
        string current = basePath;
        foreach (var part in relative.Split(PathSeparators))
        {
            current = Path.Combine(current, part);
            RejectReparsePoint(current);
        }
        if (!File.Exists(path)) throw new FileNotFoundException($"Не найден файл {relative}.");
        return path;
    }

    private static void RejectReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Ссылки на файлы и папки в оформлении недопустимы.");
    }

    private static string NewMediaPath(string root, string fileName)
    {
        Directory.CreateDirectory(root);
        RejectReparsePoint(root);
        string media = Path.Combine(root, "Media");
        Directory.CreateDirectory(media);
        RejectReparsePoint(media);
        string folder = Path.Combine("Media", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, folder));
        return Path.Combine(folder, fileName);
    }

    private ThemeDesign CopyThemeMedia(ThemeDesign source, string sourceRoot, string destinationRoot, bool reuseRelativePath)
    {
        var copied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string relative in MediaPaths(source).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string file = ResolveOwnedFile(sourceRoot, relative);
            using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            string local = Path.GetRelativePath(sourceRoot, file);
            string[] parts = local.Split(PathSeparators);
            if (reuseRelativePath && parts.Length == 3 && parts[0].Equals("Media", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(parts[1], "N", out _) && File.Exists(Path.Combine(destinationRoot, local)) &&
                SameMedia(input, file, ResolveOwnedFile(destinationRoot, local)))
            {
                copied.Add(relative, local);
                continue;
            }

            // Preserve a fresh library asset ID when opening, so reopening the same theme reuses its project copy.
            string destination = reuseRelativePath && parts.Length == 3 && parts[0].Equals("Media", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(parts[1], "N", out _) && !Directory.Exists(Path.Combine(destinationRoot, parts[0], parts[1]))
                ? CreateMediaPath(destinationRoot, local)
                : NewMediaPath(destinationRoot, Path.GetFileName(file));
            input.Position = 0;
            string created = Path.Combine(destinationRoot, destination);
            using (var output = File.Open(created, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            using var copy = File.Open(created, FileMode.Open, FileAccess.Read, FileShare.Read);
            RememberMedia(file, created, input, copy);
            copied.Add(relative, destination);
        }

        if (copied.Count == 0) return source;
        var style = source.Style;
        if (style.File != null && copied.TryGetValue(style.File, out string? background)) style = style with { File = background };
        var result = source with { Style = style };
        foreach (var scene in Scenes)
            result = result.WithLayers(scene, source.Scene(scene).Layers.Select(layer =>
                layer.Kind == "Logo" && copied.TryGetValue(layer.Text, out var logo) ? layer with { Text = logo } : layer).ToArray());
        return result;
    }

    private static string CreateMediaPath(string root, string relative)
    {
        Directory.CreateDirectory(root);
        RejectReparsePoint(root);
        string media = Path.Combine(root, "Media");
        Directory.CreateDirectory(media);
        RejectReparsePoint(media);
        string folder = Path.Combine(root, Path.GetDirectoryName(relative)!);
        Directory.CreateDirectory(folder);
        RejectReparsePoint(folder);
        return relative;
    }

    private const int FileBasicInfo = 0;
    private const int FileIdInfo = 18;

    private static MediaStamp? Stamp(FileStream file)
    {
        var handle = file.SafeFileHandle;
        if (!ReadFileTimes(handle, FileBasicInfo, out var times, (uint)Marshal.SizeOf<FileTimes>()) ||
            !ReadFileId(handle, FileIdInfo, out var id, (uint)Marshal.SizeOf<FileIdentifier>())) return null;
        return new(file.Length, times.Write, times.Change, id.Volume, id.Low, id.High);
    }

    private void RememberMedia(string source, string destination, FileStream expected, FileStream candidate)
    {
        if (_verifiedMedia.Count >= 128) _verifiedMedia.Clear();
        if (Stamp(expected) is { } sourceStamp && Stamp(candidate) is { } destinationStamp)
            _verifiedMedia[(source, destination)] = (sourceStamp, destinationStamp);
    }

    private bool SameMedia(FileStream expected, string source, string copy)
    {
        using var candidate = File.Open(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (_verifiedMedia.TryGetValue((source, copy), out var saved) &&
            Stamp(expected) is { } sourceStamp && Stamp(candidate) is { } destinationStamp &&
            saved == (sourceStamp, destinationStamp)) return true;
        if (expected.Length != candidate.Length) return false;
        Span<byte> expectedBlock = stackalloc byte[8192], candidateBlock = stackalloc byte[8192];
        while (true)
        {
            int read = expected.ReadAtLeast(expectedBlock, expectedBlock.Length, throwOnEndOfStream: false);
            if (read == 0)
            {
                RememberMedia(source, copy, expected, candidate);
                return true;
            }
            candidate.ReadExactly(candidateBlock[..read]);
            if (!expectedBlock[..read].SequenceEqual(candidateBlock[..read])) return false;
        }
    }
}
