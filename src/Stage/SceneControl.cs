using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Randomizer.Stage;

/// <summary>Во всех окнах используются одинаковое время кадра и координаты холста 1920×1080.</summary>
public sealed partial class SceneControl : FrameworkElement
{
    private static readonly Dictionary<(string, int), BitmapSource?> PhotoCache = new();
    private static readonly HashSet<(string, int)> PhotoPending = new();
    private static readonly Queue<(string, int)> PhotoOrder = new();
    private static readonly object PhotoGate = new();
    private static event Action? PhotosReady;
    private bool _animate;
    private static readonly Brush ReelFade = CreateReelFade();
    private static Brush CreateReelFade()
    {
        var fade = new LinearGradientBrush(new GradientStopCollection {
            new(Colors.Transparent, 0), new(Colors.White, .23), new(Colors.White, .77), new(Colors.Transparent, 1)
        }, 90);
        fade.Freeze();
        return fade;
    }
    private readonly SceneDesign? _card;
    private readonly StageScene? _cardScene;
    private StageScene? _editing;
    private Window? _window;
    private SceneDesign? _design;
    private MediaPlayer? _player;
    private bool IsDisplayed => IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized;
    private bool IsBlack => Editing == null && (Controller.Frame.Blackout || Controller.Frame.Phase == ScenePhase.Black);
    private StageScene CurrentScene => Editing ?? _cardScene ?? ActiveScene;
    private StageScene ActiveScene => Controller.Frame.ShowIntro || Controller.Frame.Phase == ScenePhase.Intro
        ? StageScene.Intro
        : Controller.Frame.SessionSummary ? StageScene.Summary : StageScene.Draw;
    internal StageScene? Editing
    {
        get => _editing;
        set
        {
            if (_editing == value) return;
            _editing = value;
            VisibilityChanged();
        }
    }
    public AppearanceController Controller { get; }
    public event Action? WinnerRendered;

    public SceneControl(AppearanceController controller) : this(controller, null) { }

    internal SceneControl(AppearanceController controller, SceneDesign? card, StageScene? cardScene = null)
    {
        Controller = controller;
        _card = card;
        _cardScene = cardScene;
        ClipToBounds = true;
        if (_card != null) return;
        Loaded += (_, _) =>
        {
            controller.Frame.PropertyChanged += FrameChanged;
            controller.Frame.Numbers.CollectionChanged += NumbersChanged;
            controller.Changed += Changed;
            PhotosReady += PhotosChanged;
            _window = Window.GetWindow(this);
            if (_window != null) _window.StateChanged += WindowStateChanged;
            VisibilityChanged();
        };
        Unloaded += (_, _) =>
        {
            controller.Frame.PropertyChanged -= FrameChanged;
            controller.Frame.Numbers.CollectionChanged -= NumbersChanged;
            controller.Changed -= Changed;
            PhotosReady -= PhotosChanged;
            if (_window != null) _window.StateChanged -= WindowStateChanged;
            _window = null;
            Controller.SetEditorPreview(this, null);
            Animate(false);
            _design = null;
            _player = null;
        };
        IsVisibleChanged += (_, _) => VisibilityChanged();
    }

    private void WindowStateChanged(object? sender, EventArgs e) => VisibilityChanged();

    private void VisibilityChanged()
    {
        Controller.SetEditorPreview(this, IsDisplayed ? Editing : null);
        Refresh();
    }

    private void FrameChanged(object? s, PropertyChangedEventArgs e)
    {
        if (Editing != null || !IsDisplayed || !AffectsScene(e.PropertyName)) return;
        if (!IsBlack || _design != null) Refresh();
    }
    private void NumbersChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (Editing == null && IsDisplayed && !IsBlack) InvalidateVisual();
    }

    private void PhotosChanged()
    {
        if (Controller.Frame.Kind == "Photos" && Editing == null && IsDisplayed && !IsBlack)
            InvalidateVisual();
    }

    private void Changed(object? s, EventArgs e)
    {
        if (!IsDisplayed || IsBlack) return;
        var design = Controller.Design(CurrentScene);
        if (!ReferenceEquals(_design, design) || !ReferenceEquals(_player, VisiblePlayer(design)))
            Refresh();
    }

    private MediaPlayer? VisiblePlayer(SceneDesign design) => design.Style.Visible ? Controller.Player(design.Style) : null;

    internal static bool AffectsScene(string? propertyName) => propertyName is not
        (nameof(SceneFrame.Progress) or nameof(SceneFrame.Theme) or nameof(SceneFrame.IntroTitle));

    private const double SettleSeconds = .22;
    private static double WinnerDuration(SceneFrame f) => f.SessionSummary ? 0 : f.Celebration ? 3 : f.Settling && f.Kind != "Photos" ? SettleSeconds : 0;

    private void Refresh()
    {
        var f = Controller.Frame;
        Animate(IsDisplayed && Editing == null && !IsBlack && !f.ShowIntro && !f.SessionSummary &&
            (f.Phase is ScenePhase.Running or ScenePhase.Countdown ||
             f.Phase == ScenePhase.Winner && f.Clock.Elapsed.TotalSeconds < WinnerDuration(f)));
        _design = IsDisplayed && !IsBlack ? Controller.Design(CurrentScene) : null;
        _player = _design != null ? VisiblePlayer(_design) : null;
        if (IsDisplayed) InvalidateVisual();
    }

    private void Animate(bool enabled)
    {
        if (enabled == _animate) return;
        if (enabled) CompositionTarget.Rendering += Tick;
        else CompositionTarget.Rendering -= Tick;
        _animate = enabled;
    }

    private void Tick(object? sender, EventArgs args)
    {
        var f = Controller.Frame;
        var stamp = ((RenderingEventArgs)args).RenderingTime.Ticks;
        long interval = f.Count * f.Digits > 150 || RenderCapability.Tier == 0
            ? TimeSpan.FromSeconds(.032).Ticks
            : TimeSpan.TicksPerSecond / 60;
        if (stamp != f.LastTick)
        {
            long nextTick = f.NextTick;
            if (!TickDue(ref nextTick, stamp, interval))
            {
                f.NextTick = nextTick;
                return;
            }
            f.NextTick = nextTick;
            f.LastTick = stamp;
            f.Seconds = f.Clock.Elapsed.TotalSeconds;
        }
        if (f.Phase == ScenePhase.Winner && f.Seconds >= WinnerDuration(f)) Animate(false);
        InvalidateVisual();
    }

    internal static bool TickDue(ref long nextTick, long stamp, long intervalTicks)
    {
        if (intervalTicks <= 0) throw new ArgumentOutOfRangeException(nameof(intervalTicks));
        if (nextTick < 0)
        {
            nextTick = stamp + intervalTicks;
            return true;
        }
        if (stamp < nextTick) return false;
        long periods = (stamp - nextTick) / intervalTicks + 1;
        nextTick += periods * intervalTicks;
        return true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var f = Controller.Frame;
        bool sample = Editing != null || _card != null;
        dc.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        if (!sample && (f.Blackout || f.Phase == ScenePhase.Black)) return;
        var scale = Math.Min(ActualWidth / 1920, ActualHeight / 1080);
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, (ActualWidth - 1920 * scale) / 2, (ActualHeight - 1080 * scale) / 2));
        dc.PushClip(new RectangleGeometry(StageArt.Board));
        var scene = CurrentScene;
        var design = _card ?? Controller.Design(scene);
        var theme = design.Style.Theme;
        var phase = sample ? ScenePhase.Winner : f.Phase;
        bool mode = !sample && f.Kind != "Numbers";
        bool summaryScene = scene == StageScene.Summary;
        var count = sample ? summaryScene ? 12 : 1 : phase == ScenePhase.Winner ? (mode ? f.Results.Count : f.Numbers.Count) : f.Count;
        var celebration = !sample && !summaryScene && f.Celebration && phase == ScenePhase.Winner && f.Seconds < 3 && scene == StageScene.Draw && count > 0;
        StageArt.Background(dc, Controller, design.Style);
        if ((!mode || f.SessionSummary) && count > 5 && scene == StageScene.Draw && phase != ScenePhase.Countdown)
        {
            dc.PushOpacity(.67);
            dc.DrawRectangle(StageArt.Ink(theme switch
            {
                SceneTheme.Minimal => "#FFF8EE", SceneTheme.Party => "#FFE200", _ => "#000000"
            }), null, StageArt.Board);
            dc.Pop();
        }
        if (celebration) Confetti(dc, theme, f.Seconds);
        bool shown = false;
        foreach (var original in design.Layers)
        {
            if (!original.Visible || original.Opacity <= 0) continue;
            var l = original;
            dc.PushOpacity(l.Opacity);
            if (l.Kind == "Number")
            {
                if (phase == ScenePhase.Countdown) Countdown(dc, l, f);
                else if (mode) shown = DrawMode(dc, l, f);
                else shown = Results(dc, l, theme, f, phase, count, sample, summaryScene);
            }
            else if (sample || scene == StageScene.Intro || phase != ScenePhase.Countdown)
            {
                if (!summaryScene && l.Kind == "Text" && l.Text == SceneDesign.Heading)
                {
                    if (mode) l = l with { Text = f.Title == SceneDesign.Heading ? ModeTitle(f.Kind, phase, count) : f.Title };
                    else if (phase == ScenePhase.Running || phase == ScenePhase.Ready) l = l with { Text = "РОЗЫГРЫШ" };
                    else if (celebration && theme == SceneTheme.Party) l = l with { Text = "ПОЗДРАВЛЯЕМ!" };
                    else if (count > 1) l = l with { Text = "ВЫИГРЫШНЫЕ НОМЕРА" };
                    if (theme == SceneTheme.Minimal)
                        dc.DrawRectangle(StageArt.Ink("#1531C4"), null, new(l.X - l.Width * .075, l.Y + l.Height * .95, l.Width * .15, 16));
                }
                StageArt.Label(dc, Controller, l);
            }
            dc.Pop();
        }
        dc.Pop();
        dc.Pop();
        if (shown && !sample && !summaryScene && phase == ScenePhase.Winner && scene == StageScene.Draw)
            WinnerRendered?.Invoke();
    }

    private static string ModeTitle(string kind, ScenePhase phase, int count) => phase switch
    {
        ScenePhase.Ready => "ГОТОВЫ?",
        ScenePhase.Running => kind == "Teams" ? "ФОРМИРУЕМ КОМАНДЫ" : "ВЫБИРАЕМ...",
        _ => kind switch
        { "Names" or "Photos" or "Weighted" => count > 1 ? "ПОБЕДИТЕЛИ" : "ПОБЕДИТЕЛЬ", "Tickets" => count > 1 ? "ВЫИГРЫШНЫЕ БИЛЕТЫ" : "ВЫИГРЫШНЫЙ БИЛЕТ", "Teams" => "СОСТАВ КОМАНД", "Prizes" => "РОЗЫГРЫШ ПРИЗОВ", _ => "РОЗЫГРЫШ" }
    };

    private static void Countdown(DrawingContext dc, StageLayer l, SceneFrame f)
    {
        var ink = StageArt.Ink(l.Color);
        const double r = 431;
        var center = new Point(960, 514);
        var angle = 2 * Math.PI * Math.Clamp(1 - f.Seconds % 1, .001, .999);
        var end = new Point(960 + r * Math.Sin(angle), 514 - r * Math.Cos(angle));
        dc.PushOpacity(.35);
        dc.DrawEllipse(null, new Pen(ink, 3), center, r, r);
        dc.Pop();
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            ctx.BeginFigure(new(960, 514 - r), false, false);
            ctx.ArcTo(end, new Size(r, r), 0, angle > Math.PI, SweepDirection.Clockwise, true, false);
        }
        for (int i = 4; i > 0; i--)
        {
            dc.PushOpacity(i == 1 ? 1 : .12);
            dc.DrawGeometry(null, new Pen(ink, 6 * i), arc);
            dc.Pop();
        }
        dc.DrawEllipse(ink, null, end, 11, 11);
        var s = f.Countdown.ToString(CultureInfo.InvariantCulture);
        var width = Math.Min(485, 710d / s.Length);
        for (var j = 0; j < s.Length; j++)
            StageArt.Digit(dc, s[j] - '0', l, 960 + (j + .5 - s.Length / 2d) * width, 514, width * .94, Math.Min(width * 1.33, 637));
    }

    internal static (int Columns, int Rows) Layout(int count, int digits, bool grid, Rect bounds)
    {
        if (count <= 1) return (1, 1);
        // Когда один ряд перестаёт читаться, разбиваем его на одинаковые по высоте строки.
        var ratio = bounds.Width / bounds.Height;
        var optimal = Math.Max(1, (int)Math.Round(Math.Sqrt(count * ratio / (.78 * digits + .42))));
        var columns = grid ? Math.Min(optimal, (count + 1) / 2)
            : Math.Min(count, Math.Max(optimal, (int)(bounds.Width / (digits * 44 + 44))));
        return (columns, (count + columns - 1) / columns);
    }

    private static bool Results(DrawingContext dc, StageLayer l, SceneTheme theme, SceneFrame f, ScenePhase phase, int count, bool sample, bool summaryScene)
    {
        if (count == 0) return false;
        bool running = phase == ScenePhase.Running;
        bool reels = running && f.Animation == "Барабаны";
        bool flip = running && f.Animation == "Перекидное табло";
        bool stepping = running && f.Animation == "По разрядам";
        bool premium = l.FontFamily == SceneDesign.GoldFont;
        var digits = sample ? 3 : running ? f.AnimationDigits : f.Digits;
        string[] labels = [];
        if (phase == ScenePhase.Winner)
        {
            labels = sample
                ? summaryScene ? ["7", "18", "24", "31", "42", "56", "63", "75", "81", "90", "104", "118"] : ["42"]
                : f.Numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)).ToArray();
            digits = labels.Max(s => s.Length);
        }
        var bounds = l.Bounds;
        if (summaryScene)
            bounds = SummaryLayout.DisplayArea(l);
        else if (count > 1)
        {
            var defaultSize = l.X == 960 && l.Y is 554 or 678 or 603 && l.Width is 1335 or 1440 or 1510 or 1660;
            if (defaultSize)
                bounds = new Rect(45, theme == SceneTheme.Minimal ? 354 : 310, 1830, count <= 3 && !f.GridLayout ? 402 : 681);
        }
        var (cols, rows) = Layout(count, digits, summaryScene || f.GridLayout, bounds);
        var cw = bounds.Width / cols;
        var ch = bounds.Height / rows;
        var ratio = l.FontFamily == SceneDesign.NeonFont ? 1.19 : premium ? .78 : .84;
        var gap = Math.Clamp(l.Tracking / l.FontSize, -.02, .5);
        var h = Math.Min(l.FontSize * .713, Math.Min(ch * (rows > 1 ? .78 : .974), cw * (count > 1 ? .80 : .99) / (digits * (ratio + gap))));
        if (flip) h *= .8;
        if (reels) h *= .59;
        var pitch = h * (ratio + gap) * (reels ? 1.48 : flip ? 1.2 : 1);
        pitch = Math.Min(pitch, cw / digits);
        var w = Math.Min(h * ratio * .97, pitch * .98);
        var time = f.Seconds;
        double beat = time * (reels ? 3.2 : flip ? 3.6 : 6);
        long step = (long)Math.Floor(beat);
        double fraction = beat - step;
        double scan = 0, pulse = 0, drift = 0;
        if (stepping)
        {
            // Reflect the cursor at the ends instead of jumping from the last digit to the first.
            double span = Math.Max(1, digits - 1);
            double distance = time * 2.7 % (2 * span);
            double lane = span - Math.Abs(span - distance);
            double part = lane - Math.Floor(lane);
            scan = Math.Floor(lane) + part * part * (3 - 2 * part);
            pulse = .5 + .5 * Math.Sin(time * Math.Tau * 1.15);
            drift = Math.Sin(time * Math.Tau * .9);
        }
        var current = running ? f.AnimationRow(step, count) : null;
        var next = reels || flip ? f.AnimationRow(step + 1, count) : null;
        var previous = reels ? f.AnimationRow(step - 1, count) : null;
        var following = reels ? f.AnimationRow(step + 2, count) : null;
        double settling = !sample && !f.SessionSummary && f.Settling && phase == ScenePhase.Winner
            ? Math.Pow(Math.Max(0, 1 - time / SettleSeconds), 2) : 0;
        for (int i = 0; i < count; i++)
        {
            var row = i / cols;
            var col = i % cols;
            var n = Math.Min(cols, count - row * cols);
            var cx = bounds.X + bounds.Width / 2 + (col + .5 - n / 2d) * cw;
            var cy = bounds.Y + (row + .5) * ch;
            var str = labels.Length > 0 ? labels[i] : null;
            var slots = str?.Length ?? digits;
            if (col > 0)
                dc.DrawRectangle(StageArt.Ink(l.Color), null, new Rect(cx - cw / 2, cy - h * .33, Math.Clamp(h * .027, 1.5, 7), h * .66));
            if (reels)
            {
                dc.PushClip(new RectangleGeometry(new Rect(cx - cw / 2, cy - ch / 2, cw, ch)));
                if (count < 12) dc.PushOpacityMask(ReelFade);
                for (int lane = -1; lane <= 2; lane++)
                {
                    double offset = lane - fraction;
                    if (Math.Abs(offset) > 1.42) continue;
                    string value = lane switch { -1 => previous![i], 0 => current![i], 1 => next![i], _ => following![i] };
                    double center = cx + (count == 1 ? (cw - value.Length * pitch) * l.Align / 2 : 0);
                    dc.PushOpacity(Math.Max(.05, 1 - Math.Abs(offset) * .74));
                    for (int j = 0; j < value.Length; j++)
                        StageArt.Digit(dc, value[j] - '0', l, center + (j + .5 - value.Length / 2d) * pitch,
                            cy + offset * h * 1.12, w, h);
                    dc.Pop();
                }
                if (count < 12) dc.Pop();
                dc.Pop();
                continue;
            }
            if (running)
            {
                str = flip && fraction >= .5 ? next![i] : current![i];
                slots = str.Length;
            }
            if (count == 1) cx += (cw - slots * pitch) * l.Align / 2;
            double cursor = stepping ? Math.Clamp(scan - (digits - slots) * .5, 0, slots - 1) : 0;
            if (stepping)
            {
                double x = cx + (cursor + .5 - slots / 2d) * pitch + drift * w * .045;
                double width = w * (.43 + .19 * pulse);
                double thickness = h * (.022 + .009 * pulse);
                dc.DrawRoundedRectangle(StageArt.Ink(l.Color), null,
                    new Rect(x - width / 2, cy + h * .48, width, thickness), thickness / 2, thickness / 2);
            }
            for (int j = 0; j < slots; j++)
            {
                var x = cx + (j + .5 - slots / 2d) * pitch;
                if (flip)
                    Flip(dc, l, theme, x, cy, pitch * .94, h, str![j] - '0', fraction);
                else if (stepping)
                {
                    double light = Math.Max(0, 1 - Math.Abs(j - cursor));
                    dc.PushOpacity(.62 + light * (.24 + .14 * pulse));
                    StageArt.Digit(dc, str![j] - '0', l, x, cy - light * h * (.012 + .025 * pulse), w, h);
                    dc.Pop();
                }
                else if (str != null)
                {
                    double y = cy, height = h;
                    if (settling > 0)
                    {
                        switch (f.Animation)
                        {
                            case "Барабаны":
                                y -= h * .12 * settling;
                                height *= 1 - .2 * settling;
                                break;
                            case "Перекидное табло":
                                height *= 1 - .23 * settling;
                                break;
                            case "По разрядам":
                                y += h * .08 * settling * (j + 1) / slots;
                                break;
                            default:
                                height *= 1 - .075 * settling;
                                break;
                        }
                    }
                    StageArt.Digit(dc, str[j] - '0', l, x, y, w, height);
                }
                else if (phase == ScenePhase.Ready)
                {
                    dc.PushOpacity(.74);
                    dc.DrawRoundedRectangle(StageArt.Ink(l.Color), null, new(x - w * .32, cy - h * .045, w * .64, h * .09), h * .04, h * .04);
                    dc.Pop();
                }
            }
        }
        return phase == ScenePhase.Winner;
    }

    private static void Flip(DrawingContext dc, StageLayer layer, SceneTheme theme, double x, double y, double w, double h, int digit, double phase)
    {
        bool light = theme == SceneTheme.Minimal;
        var face = StageArt.Ink(light ? "#061C3B" : "#201C2D");
        var l = light || theme == SceneTheme.Party ? layer with { Color = "#FBF3E8", Shadow = 0 } : layer;
        var rect = new Rect(x - w * .5, y - h * .59, w, h * 1.18);
        dc.DrawRoundedRectangle(face, null, rect, w * .08, w * .08);
        void Half(bool top, int value, double sy)
        {
            dc.PushClip(new RectangleGeometry(new Rect(rect.X, top ? rect.Y : y, w, rect.Height / 2)));
            dc.PushTransform(new ScaleTransform(1, sy, x, y));
            dc.DrawRoundedRectangle(face, null, rect, w * .08, w * .08);
            StageArt.Digit(dc, value, l, x, y, w * .8, h * .91);
            dc.Pop();
            dc.Pop();
        }
        double fold = Math.Clamp((phase - .2) / .6, 0, 1);
        Half(true, digit, fold <= .5 ? 1 - fold * 2 : 1);
        Half(false, digit, fold <= .5 ? 1 : fold * 2 - 1);
        dc.DrawRectangle(Brushes.Black, null, new(rect.X, y - h * .006, w, h * .012));
        foreach (var side in new[] { -.46, .46 })
            dc.DrawRoundedRectangle(Brushes.Silver, null, new(x + side * w - w * .012, y - h * .04, w * .024, h * .08), 2, 2);
    }
}
