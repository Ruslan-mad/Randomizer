using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Randomizer.Stage;

/// <summary>Редактирование и воспроизведение не изменяют состояние розыгрыша.</summary>
public sealed class AppearanceController : IDisposable
{
    private sealed record Settings(SceneDesign Draw, SceneDesign Intro, List<SceneTemplate> Templates, int NudgeStep);
    private sealed class History
    {
        public readonly List<SceneDesign> Undo = [], Redo = [];
        public object? Gesture;
    }

    private readonly Dictionary<StageScene, SceneDesign> _designs = [];
    private readonly Dictionary<StageScene, History> _history = new() { [StageScene.Draw] = new(), [StageScene.Intro] = new() };
    private readonly Dictionary<string, BitmapSource> _images = [];
    private readonly Dictionary<string, MediaPlayer> _players = [];
    private readonly Dictionary<StageScene, int> _versions = [];
    private readonly HashSet<string> _paused = [], _playing = [], _ended = [];
    private readonly Dictionary<SceneControl, StageScene> _editorPreviews = [];
    private readonly List<SceneTemplate> _templates = [];
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _dirty, _disposed;
    private bool _preserveOriginal, _keepMigrationBackup;
    private Settings? _backup;
    public bool RecoveryAvailable => _backup != null;
    private int _step = 1;
    private string? _mediaError, _saveError;
    public string? Error => _saveError ?? _mediaError;
    public bool SaveFailed => _saveError != null;
    public string DataPath { get; }
    public SceneFrame Frame { get; }
    public event EventHandler? Changed;
    public IReadOnlyList<SceneTemplate> Templates => _templates;
    public SceneDesign Design(StageScene scene) => _designs[scene];
    public StageStyle GetStyle(StageScene scene) => _designs[scene].Style;
    public IReadOnlyList<StageLayer> GetLayers(StageScene scene) => _designs[scene].Layers;
    public int NudgeStep
    {
        get => _step;
        set { _step = Math.Clamp(value, 1, 100); ScheduleSave(); }
    }

    public AppearanceController(string dataPath, SceneFrame? frame = null)
    {
        DataPath = Path.GetFullPath(dataPath);
        Frame = frame ?? new();
        foreach (var scene in Enum.GetValues<StageScene>())
            _designs[scene] = SceneDesign.BuiltIn(scene, Frame.Theme);
        _save.Tick += (_, _) =>
        {
            Flush();
            StageArt.PrepareNeonDigits(Design(StageScene.Draw));
        };
        Load();
        StageArt.PrepareNeonDigits(Design(StageScene.Draw));
        Frame.Theme = GetStyle(StageScene.Draw).Theme;
        Frame.PropertyChanged += OnFrameChanged;
        foreach (var (scene, design) in _designs.ToArray())
        {
            if (design.Style is { Background: Backdrop.Video, File: { } path })
                _ = RestoreVideo(scene, path);
        }
    }

    public void Apply(StageScene scene, SceneDesign design, object? gesture = null)
    {
        var before = _designs[scene];
        if (before == design) return;
        var history = _history[scene];
        if (gesture == null || history.Gesture != gesture)
        {
            history.Undo.Add(before);
            if (history.Undo.Count > 100) history.Undo.RemoveAt(0);
        }
        history.Gesture = gesture;
        history.Redo.Clear();
        Replace(scene, design.WithUniqueLayerIds(scene));
    }

    public void SetLayer(StageScene scene, StageLayer layer, object? gesture = null)
    {
        var d = Design(scene);
        var index = Array.FindIndex(d.Layers, x => x.Id == layer.Id);
        var safe = layer.Contained();
        if (index >= 0 && d.Layers[index] == safe) return;
        var layers = index >= 0 ? d.Layers.ToArray() : [..d.Layers, safe];
        if (index >= 0) layers[index] = safe;
        Apply(scene, d with { Layers = layers }, gesture);
    }

    public bool Undo(StageScene scene, bool redo = false)
    {
        var h = _history[scene];
        var (from, to) = redo ? (h.Redo, h.Undo) : (h.Undo, h.Redo);
        if (from.Count == 0) return false;
        h.Gesture = null;
        to.Add(Design(scene));
        var last = from[^1];
        from.RemoveAt(from.Count - 1);
        Replace(scene, last);
        return true;
    }

    private void Replace(StageScene scene, SceneDesign design)
    {
        var previous = GetStyle(scene);
        _designs[scene] = design;
        if (scene == StageScene.Draw) Frame.Theme = design.Style.Theme;
        if (previous != design.Style)
        {
            _versions[scene] = _versions.GetValueOrDefault(scene) + 1;
            if (design.Style is { Background: Backdrop.Video, File: { } path } && !_players.ContainsKey(path))
                _ = RestoreVideo(scene, path);
            SyncPlayers();
        }
        ScheduleSave();
    }

    public void SaveTemplate(StageScene scene, string name, SceneTemplate? source = null)
    {
        _templates.Add(new(Guid.NewGuid(), name.Trim(), scene, source?.Design.WithUniqueLayerIds(scene) ?? Design(scene)));
        ScheduleSave();
    }

    public void UpdateTemplate(SceneTemplate template, string? name)
    {
        var index = _templates.FindIndex(t => t.Id == template.Id);
        if (index < 0) return;
        if (name == null) _templates.RemoveAt(index);
        else _templates[index] = template with { Name = name.Trim(), Design = template.Design.WithUniqueLayerIds(template.Scene) };
        ScheduleSave();
    }

    private void OnFrameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SceneFrame.ShowIntro) or nameof(SceneFrame.Blackout) or nameof(SceneFrame.Phase))
            SyncPlayers();
    }

    internal void Report(string? error)
    {
        _mediaError = error;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string Resolve(string file)
    {
        var full = Path.GetFullPath(file, DataPath);
        if (Path.IsPathRooted(file) || !full.StartsWith(Path.TrimEndingDirectorySeparator(DataPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Путь к файлу за пределами Data.");
        if (!File.Exists(full)) throw new FileNotFoundException($"Не найден файл {file}.");
        return full;
    }

    internal async Task<string> ImportAsync(string source)
    {
        var folder = Path.Combine("Media", Guid.NewGuid().ToString("N"));
        var relative = Path.Combine(folder, Path.GetFileName(source));
        Directory.CreateDirectory(Path.Combine(DataPath, folder));
        await Task.Run(() => File.Copy(source, Path.Combine(DataPath, relative)));
        return relative;
    }

    internal BitmapSource Image(string path)
    {
        if (_images.TryGetValue(path, out var cached)) return cached;
        var bitmap = new BitmapImage();
        using var stream = File.OpenRead(Resolve(path));
        var source = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var (w, h) = (source.PixelWidth, source.PixelHeight);
        if (w <= 0 || h <= 0) throw new InvalidDataException("Пустое изображение.");
        stream.Position = 0;
        bitmap.BeginInit();
        bitmap.StreamSource = stream;
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (w > 2560 && w >= h) bitmap.DecodePixelWidth = 2560;
        if (h > 2560 && h > w) bitmap.DecodePixelHeight = 2560;
        bitmap.EndInit();
        bitmap.Freeze();
        if (_images.Count >= 24) _images.Remove(_images.Keys.First());
        return _images[path] = bitmap;
    }

    internal void ValidateImages(SceneDesign design)
    {
        if (design.Style.Background == Backdrop.Image) Image(design.Style.File!);
        foreach (var logo in design.Layers.Where(x => x.Kind == "Logo" && !string.IsNullOrEmpty(x.Text))) Image(logo.Text);
    }

    internal MediaPlayer? Player(StageStyle style) =>
        style.Background == Backdrop.Video && style.File != null ? _players.GetValueOrDefault(style.File) : null;

    internal void Pause(StageStyle style, bool paused)
    {
        if (Player(style) is not { } player) return;
        var path = style.File!;
        if (paused) _paused.Add(path);
        else
        {
            _paused.Remove(path);
            if (_ended.Remove(path)) player.Position = TimeSpan.Zero;
        }
        SyncPlayers();
    }

    internal bool Paused(StageStyle style) => style.File is { } path && (_paused.Contains(path) || _ended.Contains(path));

    // Some video codecs scrub to the nearest key frame while paused.
    private readonly Dictionary<string, TimeSpan> _pausedSeeks = [];
    internal TimeSpan EditorPosition(StageStyle style, MediaPlayer player) =>
        _pausedSeeks.GetValueOrDefault(style.File!, player.Position);

    internal void Seek(StageStyle style, TimeSpan position)
    {
        if (Player(style) is not { } player) return;
        // Seeking a stopped clip selects its new start position without starting playback.
        if (_ended.Remove(style.File!)) _paused.Add(style.File!);
        if (_paused.Contains(style.File!)) _pausedSeeks[style.File!] = position;
        player.Position = position;
    }

    // Замена возможна только после успешного открытия и проверки видеопотока.
    internal async Task<bool> PrepareVideo(StageScene scene, string path)
    {
        if (_players.ContainsKey(path)) return true;
        var version = _versions.GetValueOrDefault(scene) + 1;
        _versions[scene] = version;
        var player = new MediaPlayer { ScrubbingEnabled = true, Volume = 0, IsMuted = true };
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => signal.TrySetResult();
        player.MediaFailed += (_, e) =>
        {
            if (signal.TrySetException(e.ErrorException)) return;
            if (_players.GetValueOrDefault(path) != player) return;
            ForgetPlayer(path, player);
            Report("Воспроизведение прервано. Проверьте формат видео и доступ к файлу.");
        };
        try
        {
            player.Open(new Uri(Resolve(path)));
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (_disposed || version != _versions[scene]) return false;
            if (!player.HasVideo || player.NaturalVideoWidth == 0)
                throw new InvalidDataException("Нет поддерживаемой видеодорожки.");
            if (_players.ContainsKey(path)) return true;
            player.MediaEnded += (_, _) =>
            {
                if (_disposed || _players.GetValueOrDefault(path) != player) return;
                _ended.Add(path);
                SyncPlayer(path, player);
            };
            _players.Add(path, player);
            return true;
        }
        catch (Exception ex)
        {
            if (!_disposed && version == _versions[scene])
                Report($"Не удалось открыть «{Path.GetFileName(path)}». Проверьте файл и видеокодек. {ex.Message}");
            return false;
        }
        finally { if (_players.GetValueOrDefault(path) != player) player.Close(); }
    }

    private async Task RestoreVideo(StageScene scene, string path)
    {
        if (!await PrepareVideo(scene, path)) return;
        SyncPlayers();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private StageScene Active => Frame.ShowIntro || Frame.Phase == ScenePhase.Intro ? StageScene.Intro : StageScene.Draw;

    internal void SetEditorPreview(SceneControl preview, StageScene? scene)
    {
        if (_disposed) return;
        if (scene is { } visible)
        {
            if (_editorPreviews.TryGetValue(preview, out var previous) && previous == visible) return;
            _editorPreviews[preview] = visible;
        }
        else if (!_editorPreviews.Remove(preview)) return;
        SyncPlayers();
    }

    private StageStyle? AssignedVideo(string path) => _designs.Values.Select(d => d.Style)
        .FirstOrDefault(s => s.Background == Backdrop.Video && s.File == path);

    private StageStyle? LiveVideo(string path)
    {
        var active = GetStyle(Active);
        return !Frame.Blackout && Frame.Phase != ScenePhase.Black && active.Visible &&
            active.Background == Backdrop.Video && active.File == path ? active : null;
    }

    private StageStyle? VisibleVideo(string path) => LiveVideo(path) ?? _editorPreviews.Values.Select(GetStyle)
        .FirstOrDefault(s => s.Visible && s.Background == Backdrop.Video && s.File == path);

    private void ForgetPlayer(string path, MediaPlayer player)
    {
        _players.Remove(path);
        _pausedSeeks.Remove(path);
        _paused.Remove(path);
        _playing.Remove(path);
        _ended.Remove(path);
        player.Close();
    }

    private void SyncPlayers()
    {
        foreach (var (path, player) in _players.ToArray())
        {
            if (AssignedVideo(path) == null)
            {
                ForgetPlayer(path, player);
                continue;
            }

            SyncPlayer(path, player);
        }
    }

    private void SyncPlayer(string path, MediaPlayer player)
    {
        var live = LiveVideo(path);
        bool audible = live is { Volume: > 0 } && player.HasAudio;
        player.IsMuted = !audible;
        player.Volume = audible ? Math.Clamp(live!.Volume, 0, 1) : 0;
        var visible = live ?? VisibleVideo(path);
        if (visible != null && !_paused.Contains(path) && (!_ended.Contains(path) || visible.Loop))
        {
            bool restart = _ended.Remove(path);
            if (!_playing.Add(path) && !restart) return;
            if (restart) player.Position = TimeSpan.Zero;
            player.Play();
            if (_pausedSeeks.Remove(path, out var target)) player.Position = target;
        }
        else if (_playing.Remove(path)) player.Pause();
    }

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
        if (!_dirty) return !SaveFailed;
        var path = SettingsPath;
        var last = _saveError;
        try
        {
            Directory.CreateDirectory(DataPath);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new Settings(
                Design(StageScene.Draw), Design(StageScene.Intro), _templates, _step)));
            if (File.Exists(path))
            {
                var previous = _preserveOriginal ? path + "." + Guid.NewGuid().ToString("N") + ".corrupt" : _keepMigrationBackup ? null : path + ".bak";
                File.Replace(path + ".tmp", path, previous);
                _preserveOriginal = _keepMigrationBackup = false;
            }
            else { File.Move(path + ".tmp", path); File.Copy(path, path + ".bak", true); }
            _dirty = false;
            _saveError = null;
        }
        catch (Exception ex) { _saveError = $"Оформление не сохранено. Проверьте запись в Data. {ex.Message}"; }
        if (last != _saveError) Changed?.Invoke(this, EventArgs.Empty);
        return !SaveFailed;
    }

    private void Load()
    {
        foreach (var path in new[] { SettingsPath, SettingsPath + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? throw new InvalidDataException();
                foreach (var d in new[] { s.Draw, s.Intro }.Concat(s.Templates.Select(t => t.Design)))
                {
                    if (!Enum.IsDefined(d.Style.Theme) || !Enum.IsDefined(d.Style.Background) || d.Layers.Any(l =>
                            l != l.Contained() || l.Name == null || l.Text == null || string.IsNullOrEmpty(l.FontFamily)))
                        throw new InvalidDataException("Повреждены параметры слоёв.");
                }
                if (s.Draw.Layers.Count(l => l.Kind == "Number") != 1) throw new InvalidDataException();
                ValidateImages(s.Draw);
                ValidateImages(s.Intro);
                if (path == SettingsPath)
                {
                    Settings? prior = null;
                    string backupPath = path + ".bak";
                    bool duplicateIntro = s.Intro.Layers.GroupBy(l => l.Id).Any(g => g.Count() > 1) ||
                        s.Templates.Any(t => t.Scene == StageScene.Intro && t.Design.Layers.GroupBy(l => l.Id).Any(g => g.Count() > 1));
                    if (duplicateIntro && File.Exists(backupPath))
                    {
                        try { prior = JsonSerializer.Deserialize<Settings>(File.ReadAllText(backupPath)); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                    }
                    ApplySettings(s, prior);
                    _keepMigrationBackup = _dirty && File.Exists(backupPath);
                }
                else _backup = s;
                return;
            }
            catch (Exception ex)
            {
                _preserveOriginal = true;
                _mediaError = $"Не удалось загрузить оформление. {ex.Message}";
            }
        }
    }

    private void ApplySettings(Settings s, Settings? prior = null)
    {
        _designs[StageScene.Draw] = s.Draw.WithUniqueLayerIds(StageScene.Draw);
        _designs[StageScene.Intro] = s.Intro.WithUniqueLayerIds(StageScene.Intro, prior?.Intro);
        _dirty |= _designs[StageScene.Draw] != s.Draw || _designs[StageScene.Intro] != s.Intro;
        _templates.Clear();
        foreach (var template in s.Templates)
        {
            var matches = prior?.Templates?.Where(t => t != null && t.Id == template.Id && t.Scene == template.Scene).Take(2).ToArray();
            var design = template.Design.WithUniqueLayerIds(template.Scene, matches is { Length: 1 } ? matches[0].Design : null);
            _dirty |= design != template.Design;
            _templates.Add(design == template.Design ? template : template with { Design = design });
        }
        _step = Math.Clamp(s.NudgeStep, 1, 100);
    }

    public void RestoreBackup()
    {
        if (_backup == null) return;
        ApplySettings(_backup);
        _backup = null;
        _mediaError = null;
        Frame.Theme = GetStyle(StageScene.Draw).Theme;
        foreach (var (scene, design) in _designs)
            if (design.Style is { Background: Backdrop.Video, File: { } path })
                _ = RestoreVideo(scene, path);
        ScheduleSave();
        Flush();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Frame.PropertyChanged -= OnFrameChanged;
        Flush();
        foreach (var player in _players.Values) player.Close();
        _players.Clear();
    }
}
