using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Randomizer.Stage;

public sealed partial class AppearanceController
{
    private const int FormatVersion = 2;
    private sealed record ThemeSettings(int Version, ThemeDesign Draft, SceneTheme? BuiltIn, Guid? ThemeId,
        List<AppearanceTheme>? Themes, int NudgeStep, AppearanceTheme? Snapshot = null);
    private sealed record LegacySettings(SceneDesign Draw, SceneDesign Intro, List<SceneTemplate>? Templates, int NudgeStep);

    private static readonly JsonSerializerOptions SettingsJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private string SettingsPath => Path.Combine(DataPath, "appearance.json");
    private void ScheduleSave()
    {
        _dirty = true;
        _save.Stop();
        _save.Start();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Flush()
    {
        _save.Stop();
        if (!_dirty && (_libraryPath == null || File.Exists(SettingsPath))) return !SaveFailed;
        var path = SettingsPath;
        var last = _saveError;
        try
        {
            Directory.CreateDirectory(DataPath);
            RejectReparsePoint(DataPath);
            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                var settings = new ThemeSettings(FormatVersion, CurrentDesign, CurrentBuiltIn, CurrentThemeId,
                    _libraryPath == null ? _themes : null, _step, _selectedSnapshot);
                using (var stream = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, settings, SettingsJson);
                string backup = path + ".bak";
                if (File.Exists(backup)) RejectReparsePoint(backup);
                if (File.Exists(path))
                {
                    RejectReparsePoint(path);
                    var previous = _preserveOriginal ? path + "." + Guid.NewGuid().ToString("N") + ".corrupt" : _keepMigrationBackup ? null : backup;
                    File.Replace(temp, path, previous);
                    _preserveOriginal = _keepMigrationBackup = false;
                }
                else { File.Move(temp, path); File.Copy(path, backup, true); }
                _dirty = false;
                _saveError = null;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception ex) when (IsThemeIoError(ex)) { _saveError = $"Оформление не сохранено. Проверьте запись в Data. {ex.Message}"; }
        if (last != _saveError) Changed?.Invoke(this, EventArgs.Empty);
        if (!SaveFailed) Persisted?.Invoke();
        return !SaveFailed;
    }

    private void Load()
    {
        foreach (var path in new[] { SettingsPath, SettingsPath + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                RejectReparsePoint(DataPath);
                RejectReparsePoint(path);
                string json = File.ReadAllText(path);
                using var document = JsonDocument.Parse(json);
                bool legacy = !document.RootElement.TryGetProperty(nameof(ThemeSettings.Version), out _);
                var settings = legacy
                    ? Migrate(Deserialize<LegacySettings>(json), path == SettingsPath ? ReadLegacyBackup(path + ".bak") : null)
                    : Deserialize<ThemeSettings>(json);
                ValidateSettings(settings);
                if (path == SettingsPath)
                {
                    if (_libraryPath != null && settings.Themes is { Count: > 0 })
                    {
                        ImportLegacyThemes(settings.Themes);
                        legacy = true;
                    }
                    ApplySettings(settings);
                    _dirty = legacy;
                    _keepMigrationBackup = legacy && File.Exists(path + ".bak");
                    if (legacy) _save.Start();
                }
                else _backup = settings;
                return;
            }
            catch (Exception ex) when (IsThemeIoError(ex))
            {
                _preserveOriginal = true;
                _mediaError = $"Не удалось загрузить оформление. {ex.Message}";
            }
        }
    }

    private static T Deserialize<T>(string text) where T : class =>
        JsonSerializer.Deserialize<T>(text) ?? throw new InvalidDataException("Пустой файл оформления.");

    private static LegacySettings? ReadLegacyBackup(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            RejectReparsePoint(path);
            return Deserialize<LegacySettings>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static ThemeSettings Migrate(LegacySettings legacy, LegacySettings? backup)
    {
        ValidateScene(StageScene.Draw, legacy.Draw);
        ValidateScene(StageScene.Intro, legacy.Intro);
        var draw = legacy.Draw.WithUniqueLayerIds(StageScene.Draw);
        var intro = legacy.Intro.WithUniqueLayerIds(StageScene.Intro, backup?.Intro);
        var draft = ThemeDesign.BuiltIn(draw.Style.Theme) with { Style = draw.Style, Draw = draw.Layers, Intro = intro.Layers };
        var themes = new List<AppearanceTheme>();
        foreach (var template in legacy.Templates ?? [])
        {
            if (template == null || !Enum.IsDefined(template.Scene))
                throw new InvalidDataException("Повреждён шаблон оформления.");
            ValidateScene(template.Scene, template.Design);
            var prior = backup?.Templates?.Where(t => t != null && t.Id == template.Id && t.Scene == template.Scene).Take(2).ToArray();
            var design = template.Design.WithUniqueLayerIds(template.Scene, prior is { Length: 1 } ? prior[0].Design : null);
            var complete = ThemeDesign.BuiltIn(design.Style.Theme).WithLayers(template.Scene, design.Layers) with { Style = design.Style };
            string baseName = string.IsNullOrWhiteSpace(template.Name) ? "Тема" : template.Name.Trim();
            string name = baseName;
            for (int suffix = 2; themes.Any(theme => theme.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); suffix++)
                name = $"{baseName} ({suffix})";
            Guid id = template.Id != Guid.Empty && !themes.Any(theme => theme.Id == template.Id) ? template.Id : Guid.NewGuid();
            themes.Add(new(id, name, complete));
        }
        return new(FormatVersion, draft, draw.Style.Theme, null, themes, legacy.NudgeStep);
    }

    private void ValidateSettings(ThemeSettings settings)
    {
        if (settings.Version != FormatVersion || settings.Draft == null ||
            settings.BuiltIn is { } theme && (!Enum.IsDefined(theme) || settings.ThemeId != null))
            throw new InvalidDataException("Неизвестный формат оформления.");

        foreach (var scene in Scenes)
        {
            var design = settings.Draft.Scene(scene);
            ValidateScene(scene, design, unique: true);
            ValidateImages(design);
        }

        ValidateThemes(settings.Themes ?? []);
        if (settings.Snapshot is { } snapshot)
        {
            ValidateThemes([snapshot]);
            if (settings.ThemeId != snapshot.Id)
                throw new InvalidDataException("Снимок не соответствует выбранной теме.");
            foreach (var scene in Scenes) ValidateImages(snapshot.Design.Scene(scene));
        }
        else if (settings.ThemeId is { } id && settings.Themes?.Any(theme => theme.Id == id) != true)
            throw new InvalidDataException("Выбранная тема отсутствует.");
    }

    private static void ValidateThemes(IEnumerable<AppearanceTheme> themes)
    {
        HashSet<Guid> ids = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (var themeEntry in themes)
        {
            if (themeEntry == null || themeEntry.Id == Guid.Empty || !ids.Add(themeEntry.Id) ||
                string.IsNullOrWhiteSpace(themeEntry.Name) || !names.Add(themeEntry.Name) || themeEntry.Design == null)
                throw new InvalidDataException("Повреждена сохранённая тема.");
            foreach (var scene in Scenes) ValidateScene(scene, themeEntry.Design.Scene(scene), unique: true);
        }
    }

    private static void ValidateScene(StageScene scene, SceneDesign? design, bool unique = false)
    {
        if (design?.Style == null || !Enum.IsDefined(design.Style.Theme) || !Enum.IsDefined(design.Style.Background) ||
            design.Style != design.Style.WithBackdropOffset(design.Style.OffsetX, design.Style.OffsetY) ||
            design.Layers == null || design.Layers.Any(l =>
                l == null || l != l.Contained() || l.Name == null || l.Text == null || string.IsNullOrEmpty(l.FontFamily)))
            throw new InvalidDataException("Повреждены параметры слоёв.");
        if (scene is StageScene.Draw or StageScene.Summary && design.Layers.Count(l => l.Kind == "Number") != 1)
            throw new InvalidDataException("Оформление должно содержать один слой результатов.");
        if (unique && design.Layers.Select(l => l.Id).Distinct().Count() != design.Layers.Length)
            throw new InvalidDataException("Слои оформления имеют повторяющиеся идентификаторы.");
    }

    private void ApplySettings(ThemeSettings settings)
    {
        if (_libraryPath == null)
        {
            _themes.Clear();
            _themes.AddRange(settings.Themes ?? []);
        }
        _selectedSnapshot = settings.Snapshot ?? (_libraryPath != null && settings.ThemeId is { } id
            ? settings.Themes?.Find(theme => theme.Id == id) : null);
        CurrentBuiltIn = settings.BuiltIn;
        CurrentThemeId = settings.ThemeId;
        _builtInBaseline = CurrentBuiltIn is { } theme ? ThemeDesign.BuiltIn(theme) : null;
        _step = Math.Clamp(settings.NudgeStep, 1, 100);
        InstallDesign(settings.Draft);
    }

    public void RestoreBackup()
    {
        if (_backup == null) return;
        _mediaError = null;
        _themeError = null;
        if (_libraryPath != null && _backup.Themes is { Count: > 0 }) ImportLegacyThemes(_backup.Themes);
        ApplySettings(_backup);
        _backup = null;
        _styleHistory.Clear();
        foreach (var history in _layerHistory.Values) history.Clear();
        ScheduleSave();
        Flush();
    }
}
