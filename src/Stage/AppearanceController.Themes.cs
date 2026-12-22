using System.IO;

namespace Randomizer.Stage;

public sealed partial class AppearanceController
{
    private sealed class History<T>
    {
        private readonly record struct Entry(T Value, long Order, StageScene Scene);
        private readonly List<Entry> _undo = [], _redo = [];
        private object? _gesture;

        public void Record(T value, object? gesture, long order, StageScene scene)
        {
            if (gesture == null || _gesture != gesture || _undo.Count == 0 || _undo[^1].Scene != scene)
            {
                _undo.Add(new(value, order, scene));
                if (_undo.Count > 100) _undo.RemoveAt(0);
            }
            else _undo[^1] = _undo[^1] with { Order = order };
            _gesture = gesture;
            _redo.Clear();
        }

        public long Next(bool redo, StageScene scene)
        {
            var entries = redo ? _redo : _undo;
            return entries.Count > 0 && entries[^1].Scene == scene ? entries[^1].Order : 0;
        }

        public T Take(bool redo, T current, long order)
        {
            var (from, to) = redo ? (_redo, _undo) : (_undo, _redo);
            var prior = from[^1];
            from.RemoveAt(from.Count - 1);
            to.Add(new(current, order, prior.Scene));
            _gesture = null;
            return prior.Value;
        }

        public void Clear()
        {
            _undo.Clear();
            _redo.Clear();
            _gesture = null;
        }
    }

    private readonly Dictionary<StageScene, History<StageLayer[]>> _layerHistory;
    private readonly History<StageStyle> _styleHistory = new();
    private long _historyOrder;
    private readonly List<AppearanceTheme> _themes = [];
    private readonly string? _libraryPath;
    private AppearanceTheme? _selectedSnapshot;
    private string? _themeError;

    public IReadOnlyList<AppearanceTheme> Themes => _themes;
    public SceneTheme? CurrentBuiltIn { get; private set; }
    public Guid? CurrentThemeId { get; private set; }
    public string CurrentThemeName => _selectedSnapshot?.Name ?? FindTheme(CurrentThemeId)?.Name ??
        (CurrentBuiltIn is { } theme ? SceneDesign.Names[(int)theme] : "Несохранённая тема");
    public bool CanSaveTheme => FindTheme(CurrentThemeId) != null;
    public bool ThemeEdited => CurrentBaseline is not { } baseline || !CurrentDesign.Matches(baseline, CurrentBuiltIn != null);

    private ThemeDesign CurrentDesign => new(SharedStyle,
        Design(StageScene.Draw).Layers, Design(StageScene.Intro).Layers, Design(StageScene.Summary).Layers);
    private ThemeDesign? _builtInBaseline;
    private ThemeDesign? CurrentBaseline => _selectedSnapshot?.Design ?? FindTheme(CurrentThemeId)?.Design ?? _builtInBaseline;
    private AppearanceTheme? FindTheme(Guid? id) => id is { } key ? _themes.Find(theme => theme.Id == key) : null;

    public bool OpenBuiltIn(SceneTheme theme)
    {
        if (!Enum.IsDefined(theme)) return ThemeError("Встроенная тема недоступна.");
        SetActive(ThemeDesign.BuiltIn(theme), theme, null);
        return true;
    }

    public bool OpenSaved(Guid id)
    {
        if (FindTheme(id) is not { } theme) return ThemeError("Тема недоступна.");
        try
        {
            var design = _libraryPath == null ? theme.Design : CopyThemeMedia(theme.Design, _libraryPath, DataPath, true);
            foreach (var scene in Scenes) ValidateImages(design.Scene(scene));
            SetActive(design, null, theme.Id, _libraryPath == null ? null : theme with { Design = design });
            return true;
        }
        catch (Exception ex) when (IsThemeIoError(ex))
        {
            return ThemeError($"Не удалось открыть тему. {ex.Message}");
        }
    }

    public bool RevertTheme()
    {
        if (_selectedSnapshot is { } snapshot)
        {
            SetActive(snapshot.Design, null, snapshot.Id, snapshot);
            return true;
        }
        if (CurrentThemeId is { } id) return OpenSaved(id);
        if (CurrentBuiltIn is { } theme) return OpenBuiltIn(theme);
        return ThemeError("У текущей темы нет сохранённой версии.");
    }

    public bool SaveTheme() => ChangeThemes(() =>
    {
        int index = _themes.FindIndex(t => t.Id == CurrentThemeId);
        if (index < 0) return ThemeError("Сохраните тему под новым именем.");
        var design = CurrentDesign;
        _themes[index] = _themes[index] with { Design = LibraryDesign(design) };
        if (_libraryPath != null) _selectedSnapshot = _themes[index] with { Design = design };
        return true;
    });

    public bool SaveThemeAs(string name) => ChangeThemes(() =>
    {
        if (!TryThemeName(name, null, out var title)) return false;
        var design = CurrentDesign;
        var theme = new AppearanceTheme(Guid.NewGuid(), title, LibraryDesign(design));
        _themes.Add(theme);
        CurrentThemeId = theme.Id;
        CurrentBuiltIn = null;
        _builtInBaseline = null;
        _selectedSnapshot = _libraryPath == null ? null : theme with { Design = design };
        return true;
    });

    public bool RenameTheme(Guid id, string name) => ChangeThemes(() =>
    {
        int index = _themes.FindIndex(t => t.Id == id);
        if (index < 0) return ThemeError("Тема недоступна.");
        if (!TryThemeName(name, id, out var title)) return false;
        _themes[index] = _themes[index] with { Name = title };
        if (_selectedSnapshot?.Id == id) _selectedSnapshot = _selectedSnapshot with { Name = title };
        return true;
    });

    public bool DuplicateTheme(Guid id, string name) => ChangeThemes(() =>
    {
        if (FindTheme(id) is not { } source) return ThemeError("Тема недоступна.");
        if (!TryThemeName(name, null, out var title)) return false;
        _themes.Add(source with { Id = Guid.NewGuid(), Name = title });
        return true;
    });

    public bool DeleteTheme(Guid id) => ChangeThemes(() =>
    {
        if (_themes.RemoveAll(theme => theme.Id == id) == 0) return ThemeError("Тема недоступна.");
        if (_libraryPath == null && CurrentThemeId == id) CurrentThemeId = null;
        return true;
    });

    private ThemeDesign LibraryDesign(ThemeDesign design) => _libraryPath == null
        ? design : CopyThemeMedia(design, DataPath, _libraryPath, true);

    private void SetActive(ThemeDesign design, SceneTheme? builtIn, Guid? id, AppearanceTheme? snapshot = null)
    {
        CurrentBuiltIn = builtIn;
        CurrentThemeId = id;
        _selectedSnapshot = snapshot;
        _builtInBaseline = builtIn != null ? design : null;
        _themeError = null;
        _styleHistory.Clear();
        foreach (var history in _layerHistory.Values) history.Clear();
        CancelUnassignedVideo();
        InstallDesign(design);
        ScheduleSave();
    }

    private bool ChangeThemes(Func<bool> change)
    {
        try
        {
            using var lease = OpenLibraryLease();
            if (_libraryPath != null) RefreshLibrary();
            var themes = _themes.ToArray();
            var (builtIn, id, snapshot, baseline) = (CurrentBuiltIn, CurrentThemeId, _selectedSnapshot, _builtInBaseline);
            bool updatedLibrary = false;
            bool saved = false;
            try
            {
                if (!change()) return false;
                _themeError = null;
                if (_libraryPath != null)
                {
                    WriteLibrary(_themes);
                    updatedLibrary = true;
                }
                _dirty = true;
                saved = Flush();
                if (saved) Changed?.Invoke(this, EventArgs.Empty);
                return saved;
            }
            finally
            {
                if (!saved)
                {
                    _themes.Clear();
                    _themes.AddRange(themes);
                    (CurrentBuiltIn, CurrentThemeId, _selectedSnapshot, _builtInBaseline) = (builtIn, id, snapshot, baseline);
                    if (updatedLibrary) WriteLibrary(themes);
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        catch (Exception ex) when (IsThemeIoError(ex))
        {
            return ThemeError($"Не удалось сохранить темы. {ex.Message}");
        }
    }

    private bool TryThemeName(string? name, Guid? except, out string title)
    {
        title = name?.Trim() ?? "";
        if (title.Length == 0) return ThemeError("Введите имя темы.");
        string entered = title;
        return !_themes.Any(theme => theme.Id != except && theme.Name.Equals(entered, StringComparison.OrdinalIgnoreCase))
            || ThemeError("Тема с таким именем уже есть.");
    }

    private bool ThemeError(string message)
    {
        _themeError = message;
        Changed?.Invoke(this, EventArgs.Empty);
        return false;
    }
}
