using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Randomizer.Stage;

/// <summary>Редактирование и воспроизведение не изменяют состояние розыгрыша.</summary>
public sealed partial class AppearanceController : IDisposable
{
    private static readonly StageScene[] Scenes = Enum.GetValues<StageScene>();
    private readonly Dictionary<StageScene, SceneDesign> _designs = [];
    private readonly Dictionary<string, BitmapSource> _images = [];
    private readonly Dictionary<string, MediaPlayer> _players = [];
    private readonly Dictionary<string, Task<bool>> _opening = [];
    private readonly HashSet<MediaPlayer> _openingPlayers = [];
    private readonly CancellationTokenSource _mediaLifetime = new();
    private int _videoVersion;
    private string? _requestedVideo;
    private readonly HashSet<string> _paused = [], _playing = [], _ended = [];
    private readonly Dictionary<SceneControl, StageScene> _editorPreviews = [];
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _dirty, _disposed;
    private bool _preserveOriginal, _keepMigrationBackup;
    private ThemeSettings? _backup;
    public bool RecoveryAvailable => _backup != null;
    private int _step = 1;
    private string? _mediaError, _saveError;
    public string? Error => _saveError ?? _themeError ?? _mediaError;
    public bool SaveFailed => _saveError != null;
    public string DataPath { get; }
    public SceneFrame Frame { get; }
    public event EventHandler? Changed;
    public event Action? Persisted;
    public SceneDesign Design(StageScene scene) => _designs[scene];
    public StageStyle SharedStyle => Design(StageScene.Draw).Style;
    public StageStyle GetStyle(StageScene scene) => Design(scene).Style;
    public IReadOnlyList<StageLayer> GetLayers(StageScene scene) => _designs[scene].Layers;
    public int NudgeStep
    {
        get => _step;
        set { _step = Math.Clamp(value, 1, 100); ScheduleSave(); }
    }

    public AppearanceController(string dataPath, SceneFrame? frame = null, string? libraryPath = null)
    {
        DataPath = Path.GetFullPath(dataPath);
        _libraryPath = libraryPath == null ? null : Path.GetFullPath(libraryPath);
        Frame = frame ?? new();
        _layerHistory = Scenes.ToDictionary(scene => scene, _ => new History<StageLayer[]>());
        CurrentBuiltIn = Frame.Theme;
        _builtInBaseline = ThemeDesign.BuiltIn(Frame.Theme);
        InstallDesign(_builtInBaseline);
        _save.Tick += (_, _) =>
        {
            Flush();
            StageArt.PrepareNeonDigits(Design(StageScene.Draw));
        };
        Load();
        if (_libraryPath != null) LoadLibrary();
        StageArt.PrepareNeonDigits(Design(StageScene.Draw));
        Frame.PropertyChanged += OnFrameChanged;
        EnsureSharedVideo();
    }

    public void Apply(StageScene scene, SceneDesign design, object? gesture = null)
    {
        var before = Design(scene);
        var style = design.Style.WithBackdropOffset(design.Style.OffsetX, design.Style.OffsetY);
        if (!ReferenceEquals(style, design.Style)) design = design with { Style = style };
        bool changedStyle = SharedStyle != style;
        bool changedLayers = !before.Layers.SequenceEqual(design.Layers);
        if (!changedStyle && !changedLayers) return;
        if (changedStyle)
        {
            _styleHistory.Record(SharedStyle, gesture, ++_historyOrder, scene);
            InstallStyle(design.Style);
        }
        if (changedLayers)
        {
            _layerHistory[scene].Record(before.Layers, gesture, ++_historyOrder, scene);
            _designs[scene] = design.WithUniqueLayerIds(scene);
        }
        ScheduleSave();
    }

    public void SetStyle(StageStyle style, object? gesture = null) => SetStyle(StageScene.Draw, style, gesture);

    public void SetStyle(StageScene scene, StageStyle style, object? gesture = null) =>
        Apply(scene, Design(scene) with { Style = style }, gesture);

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
        var layers = _layerHistory[scene];
        long styleOrder = _styleHistory.Next(redo, scene), layerOrder = layers.Next(redo, scene);
        if (styleOrder == 0 && layerOrder == 0) return false;
        if (styleOrder > layerOrder)
            InstallStyle(_styleHistory.Take(redo, SharedStyle, ++_historyOrder));
        else
            _designs[scene] = Design(scene) with { Layers = layers.Take(redo, Design(scene).Layers, ++_historyOrder) };
        ScheduleSave();
        return true;
    }

    private void InstallDesign(ThemeDesign design)
    {
        var previous = _designs.Count == 0 ? null : SharedStyle;
        foreach (var scene in Scenes) _designs[scene] = design.Scene(scene);
        Frame.Theme = design.Style.Theme;
        if (!SameVideoState(previous, design.Style)) OnStyleChanged();
    }

    private void InstallStyle(StageStyle style)
    {
        var previous = SharedStyle;
        if (previous == style) return;
        foreach (var scene in Scenes) _designs[scene] = Design(scene) with { Style = style };
        Frame.Theme = style.Theme;
        if (!SameVideoState(previous, style)) OnStyleChanged();
        else CancelUnassignedVideo();
    }

    private static bool SameVideoState(StageStyle? first, StageStyle second) =>
        first != null && first.Background == second.Background && first.File == second.File &&
        first.Visible == second.Visible && first.Loop == second.Loop && first.Volume == second.Volume;

    private void CancelUnassignedVideo()
    {
        if (_requestedVideo == null || AssignedVideo(_requestedVideo) != null) return;
        _videoVersion++;
        _requestedVideo = null;
        SyncPlayers();
    }

    private void OnStyleChanged()
    {
        _videoVersion++;
        _requestedVideo = null;
        SyncPlayers();
        EnsureSharedVideo();
    }

    private void EnsureSharedVideo()
    {
        if (SharedStyle is { Background: Backdrop.Video, File: { } path } && !_players.ContainsKey(path) && _requestedVideo != path)
            _ = PrepareVideo(path);
    }

    private void OnFrameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SceneFrame.ShowIntro) or nameof(SceneFrame.Blackout) or nameof(SceneFrame.Phase) or nameof(SceneFrame.SessionSummary))
            SyncPlayers();
    }

    internal void Report(string? error)
    {
        _mediaError = error;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private string Resolve(string file) => ResolveOwnedFile(DataPath, file);

    internal async Task<string> ImportAsync(string source)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AppearanceController));
        var relative = NewMediaPath(DataPath, Path.GetFileName(source));
        var token = _mediaLifetime.Token;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var output = new FileStream(Path.Combine(DataPath, relative), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await input.CopyToAsync(output, token);
        token.ThrowIfCancellationRequested();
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
    internal Task<bool> PrepareVideo(StageScene scene, string path) => PrepareVideo(path);

    private async Task<bool> PrepareVideo(string path)
    {
        if (_disposed) return false;
        int version = ++_videoVersion;
        _requestedVideo = path;
        SyncPlayers();
        if (_players.ContainsKey(path)) return true;
        if (!_opening.TryGetValue(path, out var pending))
        {
            pending = OpenVideo(path);
            _opening.Add(path, pending);
        }
        try
        {
            bool opened = await pending;
            return !_disposed && version == _videoVersion && opened;
        }
        catch (Exception ex)
        {
            if (!_disposed && version == _videoVersion)
                Report($"Не удалось открыть «{Path.GetFileName(path)}». Проверьте файл и видеокодек. {ex.Message}");
            return false;
        }
        finally
        {
            if (_opening.GetValueOrDefault(path) == pending) _opening.Remove(path);
            if (version == _videoVersion && !_players.ContainsKey(path))
            {
                _requestedVideo = null;
                SyncPlayers();
            }
        }
    }

    private async Task<bool> OpenVideo(string path)
    {
        var player = new MediaPlayer { ScrubbingEnabled = true, Volume = 0, IsMuted = true };
        _openingPlayers.Add(player);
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
            await signal.Task.WaitAsync(TimeSpan.FromSeconds(15), _mediaLifetime.Token);
            if (_disposed || _requestedVideo != path && AssignedVideo(path) == null) return false;
            if (!player.HasVideo || player.NaturalVideoWidth == 0)
                throw new InvalidDataException("Нет поддерживаемой видеодорожки.");
            player.MediaEnded += (_, _) =>
            {
                if (_disposed || _players.GetValueOrDefault(path) != player) return;
                _ended.Add(path);
                SyncPlayer(path, player);
            };
            _players.Add(path, player);
            if (AssignedVideo(path) != null)
            {
                SyncPlayer(path, player);
                Changed?.Invoke(this, EventArgs.Empty);
            }
            return true;
        }
        finally
        {
            _openingPlayers.Remove(player);
            if (!_disposed && _players.GetValueOrDefault(path) != player) player.Close();
        }
    }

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

    private StageStyle? AssignedVideo(string path) =>
        SharedStyle.Background == Backdrop.Video && SharedStyle.File == path ? SharedStyle : null;

    private StageStyle? LiveVideo(string path)
    {
        var active = SharedStyle;
        return !Frame.Blackout && Frame.Phase != ScenePhase.Black && active.Visible &&
            active.Background == Backdrop.Video && active.File == path ? active : null;
    }

    private StageStyle? VisibleVideo(string path) => LiveVideo(path) ??
        (_editorPreviews.Count != 0 && AssignedVideo(path) is { Visible: true } style ? style : null);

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
            if (AssignedVideo(path) == null && _requestedVideo != path)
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mediaLifetime.Cancel();
        Frame.PropertyChanged -= OnFrameChanged;
        foreach (var player in _openingPlayers) player.Close();
        foreach (var player in _players.Values) player.Close();
        _openingPlayers.Clear();
        _players.Clear();
        _mediaLifetime.Dispose();
        Flush();
    }
}
