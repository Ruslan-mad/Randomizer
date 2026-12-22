using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace Randomizer;

public sealed partial class SoundController : IDisposable
{
    private sealed class EventSetting
    {
        public string File { get; set; } = "";
        public int Volume { get; set; }
        public bool Enabled { get; set; } = true;
    }

    private sealed class Settings
    {
        public bool Enabled { get; set; } = true;
        public int Volume { get; set; } = 75;
        public Dictionary<string, EventSetting> Events { get; set; } = [];
    }

    private sealed record Cue(string Key, string Label, string Preset, string Glyph, int Volume)
    {
        public string Path => System.IO.Path.Combine("Sounds", Key + "-v2.wav");
    }

    private static readonly Cue[] Cues =
    [
        new("Countdown", "Обратный отсчёт", "Импульс", "\uE916", 60),
        new("Spin", "Вращение", "Барабан", "\uE895", 45),
        new("Stop", "Остановка", "Щелчок", "\uE71A", 70),
        new("Win", "Победа", "Фанфары", "\uE7C1", 90)
    ];

    private sealed record Track(Cue Cue, bool Preview, bool Loop);
    private readonly Dictionary<MediaPlayer, Track> players = [];
    private readonly string dataDirectory;
    private readonly string settingsPath;
    private readonly Action<string> report;
    private readonly Func<string, bool>? confirmRecovery;
    private Settings settings;
    private CancellationTokenSource? sequencePreview;
    private bool spinning;
    private bool allowSave = true;
    private bool unsaved;
    private bool disposed;

    public event Action? Changed;
    public event Action? Persisted;

    public IReadOnlyList<string> ReferencedFiles() => settings.Events.Values.Select(item => item.File)
        .Where(path => !Cues.Any(cue => StringComparer.OrdinalIgnoreCase.Equals(cue.Path, path)))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool Flush() => !unsaved || Save();

    public SoundController(string dataDirectory, Action<string> report, Func<string, bool>? confirmRecovery = null)
    {
        this.dataDirectory = Path.GetFullPath(dataDirectory);
        this.report = report;
        this.confirmRecovery = confirmRecovery;
        settingsPath = Path.Combine(this.dataDirectory, "sound.json");
        settings = Load();
        try
        {
            Directory.CreateDirectory(Path.Combine(this.dataDirectory, "Sounds"));
            foreach (var cue in Cues)
            {
                string path = Resolve(cue.Path);
                if (!File.Exists(path)) SoundWaves.Write(path, cue.Key);
            }
            if (!File.Exists(settingsPath)) Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            report($"Не удалось создать встроенные звуки. {ex.Message}");
        }
    }

    public bool Enabled
    {
        get => settings.Enabled;
        set
        {
            if (value == Enabled) return;
            settings.Enabled = value;
            if (!value)
            {
                StopPreview();
                CloseWhere(_ => true);
            }
            else if (spinning) Spin();
            Update();
        }
    }

    public int Volume
    {
        get => settings.Volume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (value == Volume) return;
            settings.Volume = value;
            Update();
        }
    }

    public void Countdown() => Play(Cues[0]);

    public void CountdownTick()
    {
        var cue = Cues[0];
        if (settings.Events[cue.Key].File == cue.Path) Play(cue);
    }

    public void Spin()
    {
        spinning = true;
        if (!players.Values.Any(track => track.Loop)) Play(Cues[1], loop: true);
    }

    public void Stop() { StopSpin(); Play(Cues[2]); }
    public void Win() { StopSpin(); Play(Cues[3]); }

    private void StopSpin()
    {
        spinning = false;
        CloseWhere(track => track.Loop);
    }

    public void Silence()
    {
        spinning = false;
        StopPreview();
        CloseWhere(_ => true);
    }

    public void StopPreview()
    {
        sequencePreview?.Cancel();
        sequencePreview = null;
        CloseWhere(track => track.Preview);
    }

    private void Update()
    {
        foreach (var (player, track) in players.ToArray())
        {
            if (!settings.Events[track.Cue.Key].Enabled) Close(player);
            else player.Volume = Gain(track.Cue);
        }
        Save();
        Changed?.Invoke();
    }

    private double Gain(Cue cue) => settings.Events[cue.Key].Volume * Volume / 10000d;

    private void Play(Cue cue, bool preview = false, bool loop = false)
    {
        var item = settings.Events[cue.Key];
        if (disposed || !Enabled || !item.Enabled) return;
        MediaPlayer? player = null;
        try
        {
            string path = Resolve(item.File);
            if (!File.Exists(path)) throw new FileNotFoundException($"Файл «{Path.GetFileName(path)}» не найден.");
            CloseWhere(t => t.Cue == cue && t.Preview == preview);
            player = new MediaPlayer { Volume = Gain(cue) };
            players.Add(player, new Track(cue, preview, loop));
            player.MediaFailed += MediaFailed;
            player.MediaEnded += MediaEnded;
            player.Open(new Uri(path));
            player.Play();
        }
        catch (Exception ex)
        {
            if (player != null) Close(player);
            report($"Не удалось воспроизвести звук «{cue.Label}». {ex.Message}");
        }
    }

    private void MediaEnded(object? sender, EventArgs args)
    {
        if (sender is not MediaPlayer player || !players.TryGetValue(player, out var track)) return;
        if (!track.Loop) { Close(player); return; }
        try
        {
            player.Position = TimeSpan.Zero;
            player.Play();
        }
        catch (Exception ex)
        {
            Close(player);
            report($"Не удалось повторить звук вращения. {ex.Message}");
        }
    }

    private void MediaFailed(object? sender, ExceptionEventArgs args)
    {
        if (sender is not MediaPlayer player || !players.TryGetValue(player, out var track)) return;
        Close(player);
        report($"Звук «{track.Cue.Label}» недоступен. Проверьте файл и устройство вывода. {args.ErrorException.Message}");
    }

    private void CloseWhere(Func<Track, bool> condition)
    {
        foreach (var (player, track) in players.ToArray())
            if (condition(track)) Close(player);
    }

    private void Close(MediaPlayer player)
    {
        if (!players.Remove(player)) return;
        player.MediaEnded -= MediaEnded;
        player.MediaFailed -= MediaFailed;
        try { player.Close(); }
        catch (Exception ex) { report($"Не удалось закрыть аудиофайл. {ex.Message}"); }
    }

    private async Task PreviewSequence()
    {
        StopPreview();
        if (!Enabled) return;
        using var source = new CancellationTokenSource();
        sequencePreview = source;
        try
        {
            foreach (var cue in Cues)
            {
                source.Token.ThrowIfCancellationRequested();
                CloseWhere(t => t.Preview);
                Play(cue, preview: true);
                await Task.Delay(cue.Key switch { "Countdown" => 850, "Spin" => 2000, "Stop" => 400, _ => 2200 }, source.Token);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally
        {
            if (sequencePreview == source) StopPreview();
        }
    }

    private string Resolve(string relative)
    {
        string path = Path.GetFullPath(relative, dataDirectory);
        var local = Path.GetRelativePath(dataDirectory, path);
        if (Path.IsPathRooted(relative) || local == ".." || local.StartsWith("..\\", StringComparison.Ordinal))
            throw new InvalidDataException("Путь к звуку должен находиться в папке Data.");
        return path;
    }

    private static Settings Defaults() => new()
    {
        Events = Cues.ToDictionary(c => c.Key, c => new EventSetting { File = c.Path, Volume = c.Volume })
    };

    private Settings ReadSettings(string path)
    {
        var value = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path));
        if (value?.Events == null || value.Volume is < 0 or > 100)
            throw new JsonException("Не задана общая громкость или список звуков.");
        foreach (var cue in Cues)
        {
            if (!value.Events.TryGetValue(cue.Key, out var item) || item == null ||
                string.IsNullOrWhiteSpace(item.File) || item.Volume is < 0 or > 100)
                throw new JsonException($"Неверная настройка «{cue.Label}».");
            _ = Resolve(item.File);
        }
        return value;
    }

    private static bool IsFileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException;

    private Settings Load()
    {
        string backup = settingsPath + ".bak";
        if (!File.Exists(settingsPath) && !File.Exists(backup)) return Defaults();
        try { return ReadSettings(settingsPath); }
        catch (Exception ex) when (IsFileError(ex))
        {
            allowSave = false;
            try
            {
                var restored = ReadSettings(backup);
                string message = $"Не удалось прочитать настройки звука. {ex.Message}\nВосстановить резервную копию? Исходный файл останется в Data.";
                if (confirmRecovery?.Invoke(message) != true)
                {
                    report("Настройки звука не восстановлены. Изменения действуют до выхода из программы.");
                    return Defaults();
                }
                if (File.Exists(settingsPath))
                    File.Move(settingsPath, settingsPath + $".corrupt-{Guid.NewGuid():N}");
                allowSave = true;
                return restored;
            }
            catch (Exception error) when (IsFileError(error))
            {
                report($"Не удалось восстановить звук. Исходные данные сохранены. Изменения действуют до выхода. {error.Message}");
                return Defaults();
            }
        }
    }

    private bool Save()
    {
        if (!allowSave)
        {
            unsaved = true;
            return false;
        }
        try
        {
            Directory.CreateDirectory(dataDirectory);
            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            foreach (string target in new[] { settingsPath, settingsPath + ".bak" })
            {
                string temp = target + $".{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(temp, json);
                    File.Move(temp, target, true);
                }
                finally { File.Delete(temp); }
            }
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            unsaved = true;
            report($"Не удалось сохранить настройки звука или их копию. {ex.Message}");
            return false;
        }
        unsaved = false;
        Persisted?.Invoke();
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        Silence();
    }
}
