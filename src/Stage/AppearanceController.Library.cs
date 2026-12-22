using System.IO;
using System.Text.Json;

namespace Randomizer.Stage;

public sealed partial class AppearanceController
{
    private string LibraryFile => Path.Combine(_libraryPath!, "themes.json");

    private static bool IsThemeIoError(Exception error) => error is IOException or UnauthorizedAccessException or
        JsonException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException;

    private FileStream? OpenLibraryLease()
    {
        if (_libraryPath == null) return null;
        Directory.CreateDirectory(_libraryPath);
        RejectReparsePoint(_libraryPath);
        string file = Path.Combine(_libraryPath, ".themes.lock");
        if (File.Exists(file)) RejectReparsePoint(file);
        return File.Open(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void LoadLibrary()
    {
        try { RefreshLibrary(); }
        catch (Exception ex) when (IsThemeIoError(ex)) { _themeError = $"Не удалось загрузить библиотеку тем. {ex.Message}"; }
    }

    private void RefreshLibrary()
    {
        if (Directory.Exists(_libraryPath)) RejectReparsePoint(_libraryPath!);
        List<AppearanceTheme> themes = [];
        if (File.Exists(LibraryFile))
        {
            RejectReparsePoint(LibraryFile);
            themes = Deserialize<List<AppearanceTheme>>(File.ReadAllText(LibraryFile));
            ValidateThemes(themes);
        }
        _themes.Clear();
        _themes.AddRange(themes);
    }

    private void ImportLegacyThemes(IEnumerable<AppearanceTheme> saved)
    {
        using var lease = OpenLibraryLease();
        RefreshLibrary();
        var migrated = _themes.ToList();
        foreach (var theme in saved)
        {
            if (migrated.Any(entry => entry.Id == theme.Id)) continue;
            string name = theme.Name;
            for (int suffix = 2; migrated.Any(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
                name = $"{theme.Name} ({suffix})";
            migrated.Add(theme with { Name = name, Design = LibraryDesign(theme.Design) });
        }
        if (migrated.Count == _themes.Count) return;
        WriteLibrary(migrated);
        _themes.AddRange(migrated.Skip(_themes.Count));
    }

    private void WriteLibrary(IReadOnlyCollection<AppearanceTheme> themes)
    {
        RejectReparsePoint(_libraryPath!);
        string tmp = Path.Combine(_libraryPath!, $".themes-{Guid.NewGuid():N}.tmp");
        using (var stream = File.Open(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(stream, themes);
        if (File.Exists(LibraryFile)) RejectReparsePoint(LibraryFile);
        File.Move(tmp, LibraryFile, true);
    }
}
