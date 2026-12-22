using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Randomizer.Stage;

public enum ScenePhase { Ready, Countdown, Running, Winner, Intro, Black }
public enum SceneTheme { Minimal, Premium, Neon, Party }
public enum StageScene { Draw, Intro, Summary }

/// <summary>Единый кадр сцены, который обновляет приложение и читают Preview/TV.</summary>
public sealed class SceneFrame : INotifyPropertyChanged
{
    private string _kind = "Numbers";
    private IReadOnlyList<SceneItem> _candidates = [];
    private IReadOnlyList<SceneItem> _results = [];
    private ScenePhase _phase;
    private SceneTheme _theme = SceneTheme.Premium;
    private string _title = "ВЫИГРЫШНЫЙ НОМЕР";
    private string _animation = "Перебор";
    private int _textSpeed = 5;
    private int _digits = 3;
    private int _count = 1;
    private bool _gridLayout;
    private int _summaryColumns;
    private int _countdown;
    private double _progress;
    private bool _showIntro;
    private bool _showPhotoNames = true;
    private bool _blackout;
    private bool _sessionSummary;
    internal bool Settling { get; private set; }
    private bool _celebration = true;
    private string? _introTitle = "РОЗЫГРЫШ НАЧИНАЕТСЯ";

    private readonly NumberAnimation _numberAnimation = new();
    public void StartNumberAnimation(int from, int to) => _numberAnimation.Start(from, to);
    internal int AnimationDigits => _numberAnimation.Digits;
    internal string[] AnimationRow(long step, int count) => _numberAnimation.Row(step, count);

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Kind { get => _kind; set => Set(ref _kind, value ?? "Numbers"); }
    public IReadOnlyList<SceneItem> Candidates { get => _candidates; set => Set(ref _candidates, value ?? []); }
    public IReadOnlyList<SceneItem> Results { get => _results; set => Set(ref _results, value ?? []); }
    public PhotoPreloader Photos { get; } = new();
    public bool ShowPhotoNames { get => _showPhotoNames; set => Set(ref _showPhotoNames, value); }
    public ObservableCollection<int> Numbers { get; } = [];

    internal readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    internal double Seconds { get; set; }
    internal long LastTick { get; set; } = -1;
    internal long NextTick { get; set; } = -1;
    public ScenePhase Phase
    {
        get => _phase;
        set
        {
            if (_phase == value) return;
            Settling = _phase == ScenePhase.Running && value == ScenePhase.Winner;
            Clock.Restart();
            Seconds = 0;
            LastTick = -1;
            NextTick = -1;
            Set(ref _phase, value);
        }
    }
    public SceneTheme Theme { get => _theme; set => Set(ref _theme, value); }
    public string Title { get => _title; set => Set(ref _title, value ?? string.Empty); }
    public string Animation { get => _animation; set => Set(ref _animation, value ?? "Перебор"); }
    public int TextSpeed { get => _textSpeed; set => Set(ref _textSpeed, Math.Clamp(value, 1, 12)); }
    public int Digits { get => _digits; set => Set(ref _digits, Math.Clamp(value, 1, 9)); }
    public int Count { get => _count; set => Set(ref _count, Math.Clamp(value, 1, 100)); }
    public bool GridLayout { get => _gridLayout; set => Set(ref _gridLayout, value); }
    public int SummaryColumns { get => _summaryColumns; set => Set(ref _summaryColumns, Math.Clamp(value, 0, 100)); }
    public int Countdown { get => _countdown; set => Set(ref _countdown, Math.Max(0, value)); }
    public double Progress { get => _progress; set => Set(ref _progress, Math.Clamp(value, 0, 1)); }
    public bool ShowIntro { get => _showIntro; set => Set(ref _showIntro, value); }
    public bool Blackout { get => _blackout; set => Set(ref _blackout, value); }
    public bool SessionSummary { get => _sessionSummary; set => Set(ref _sessionSummary, value); }
    public bool Celebration { get => _celebration; set => Set(ref _celebration, value); }
    public string? IntroTitle { get => _introTitle; set => Set(ref _introTitle, value); }
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    { if (EqualityComparer<T>.Default.Equals(field, value)) return; field = value; PropertyChanged?.Invoke(this, new(name)); }
}

public sealed record SceneItem(string Label, string? ImagePath = null, string? Group = null);
