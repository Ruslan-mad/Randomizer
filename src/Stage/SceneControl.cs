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
    private StageScene? _editing;
    internal StageScene? Editing
    {
        get => _editing;
        set { _editing = value; Refresh(); }
    }
    public AppearanceController Controller { get; }
    public event Action? WinnerRendered;

    public SceneControl(AppearanceController controller) : this(controller, null) { }

    internal SceneControl(AppearanceController controller, SceneDesign? card)
    {
        Controller = controller;
        _card = card;
        ClipToBounds = true;
        if (_card != null) return;
        Loaded += (_, _) =>
        {
            controller.Frame.PropertyChanged += FrameChanged;
            controller.Frame.Numbers.CollectionChanged += NumbersChanged;
            controller.Changed += Changed;
            PhotosReady += InvalidateVisual;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            controller.Frame.PropertyChanged -= FrameChanged;
            controller.Frame.Numbers.CollectionChanged -= NumbersChanged;
            controller.Changed -= Changed;
            PhotosReady -= InvalidateVisual;
            Animate(false);
        };
        IsVisibleChanged += (_, _) => Refresh();
    }

    private void FrameChanged(object? s, PropertyChangedEventArgs e) => Refresh();
    private void NumbersChanged(object? s, NotifyCollectionChangedEventArgs e) => InvalidateVisual();
    private void Changed(object? s, EventArgs e) => Refresh();

    private const double SettleSeconds = .22;
    private static double WinnerDuration(SceneFrame f) => f.SessionSummary ? 0 : f.Celebration ? 3 : f.Settling && f.Kind == "Numbers" ? SettleSeconds : 0;

    private void Refresh()
    {
        var f = Controller.Frame;
        Animate(IsLoaded && IsVisible && Editing == null && !f.Blackout && !f.ShowIntro &&
            (f.Phase is ScenePhase.Running or ScenePhase.Countdown ||
             f.Phase == ScenePhase.Winner && f.Clock.Elapsed.TotalSeconds < WinnerDuration(f)));
        InvalidateVisual();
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
        if (stamp != f.LastTick)
        {
            var seconds = f.Clock.Elapsed.TotalSeconds;
            // При плотной сетке уменьшаем частоту анимации, сохраняя все результаты.
            if (seconds - f.Seconds < (f.Count * f.Digits > 150 || RenderCapability.Tier == 0 ? .032 : .014)) return;
            f.LastTick = stamp;
            f.Seconds = seconds;
        }
        if (f.Phase == ScenePhase.Winner && f.Seconds >= WinnerDuration(f)) Animate(false);
        InvalidateVisual();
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
        var scene = Editing ?? (f.ShowIntro || f.Phase == ScenePhase.Intro ? StageScene.Intro : StageScene.Draw);
        var design = _card ?? Controller.Design(scene);
        var theme = design.Style.Theme;
        var phase = sample ? ScenePhase.Winner : f.Phase;
        bool mode = !sample && f.Kind != "Numbers";
        var count = sample ? 1 : phase == ScenePhase.Winner ? (mode ? f.Results.Count : f.Numbers.Count) : f.Count;
        var celebration = !sample && !f.SessionSummary && f.Celebration && phase == ScenePhase.Winner && f.Seconds < 3 && scene == StageScene.Draw && count > 0;
        StageArt.Background(dc, Controller, design.Style);
        if (!mode && count > 5 && scene == StageScene.Draw && phase != ScenePhase.Countdown)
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
                else shown = Results(dc, l, theme, f, phase, count, sample);
            }
            else if (sample || scene == StageScene.Intro || phase != ScenePhase.Countdown)
            {
                if (!sample && f.SessionSummary && scene == StageScene.Draw && l.Kind == "Text" && (l.Text == SceneDesign.Heading || l.Name == "Заголовок"))
                    l = l with { Text = "ИТОГИ СЕССИИ" };
                else if (l.Kind == "Text" && l.Text == SceneDesign.Heading)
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
        if (shown && !sample && !f.SessionSummary && phase == ScenePhase.Winner && scene == StageScene.Draw)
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

    private static bool Results(DrawingContext dc, StageLayer l, SceneTheme theme, SceneFrame f, ScenePhase phase, int count, bool sample)
    {
        if (count == 0) return false;
        bool running = phase == ScenePhase.Running;
        bool reels = running && f.Animation == "Барабаны";
        bool flip = running && f.Animation == "Перекидное табло";
        bool stepping = running && f.Animation == "По разрядам";
        bool premium = l.FontFamily == SceneDesign.GoldFont;
        var digits = sample ? 3 : f.Digits;
        string[] labels = [];
        if (phase == ScenePhase.Winner)
        {
            labels = sample ? ["42"] : f.Numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)).ToArray();
            digits = labels.Max(s => s.Length);
        }
        var bounds = l.Bounds;
        if (count > 1)
        {
            var defaultSize = l.X == 960 && l.Y is 554 or 678 or 603 && l.Width is 1335 or 1440 or 1510 or 1660;
            if (defaultSize)
                bounds = new Rect(45, theme == SceneTheme.Minimal ? 354 : 310, 1830, count <= 3 && !f.GridLayout ? 402 : 681);
        }
        var (cols, rows) = Layout(count, digits, f.GridLayout, bounds);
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
            if (count == 1) cx += (cw - slots * pitch) * l.Align / 2;
            for (int j = 0; j < slots; j++)
            {
                var x = cx + (j + .5 - slots / 2d) * pitch;
                var seed = i * 7 + j * 3;
                if (str != null)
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
                else if (reels)
                {
                    var t = time * (4.8 + (j % 4) * .32) + seed;
                    dc.PushClip(new RectangleGeometry(new(x - pitch / 2, cy - .5 * ch, pitch, ch)));
                    if (count < 12) dc.PushOpacityMask(ReelFade);
                    for (int k = -1; k <= 2; k++)
                    {
                        var offset = k - t % 1;
                        if (Math.Abs(offset) > 1.42) continue;
                        dc.PushOpacity(Math.Max(.05, 1 - Math.Abs(offset) * .74));
                        StageArt.Digit(dc, ((int)t + k + 10) % 10, l, x, cy + offset * h * 1.12, w, h);
                        dc.Pop();
                    }
                    if (count < 12) dc.Pop();
                    dc.Pop();
                }
                else if (flip) Flip(dc, l, theme, x, cy, pitch * .94, h, time * 4 + seed + .2 * j);
                else
                {
                    var t = time * 18;
                    if (stepping)
                    {
                        var cycle = Math.Max(2, (slots + 1) * .43);
                        var stopAt = .45 + j * (cycle - .48) / slots;
                        var progress = time % cycle;
                        t = (time - Math.Max(progress - stopAt, 0)) * 18;
                        if (progress < stopAt) dc.PushOpacity(.5);
                        else dc.PushOpacity(1);
                    }
                    StageArt.Digit(dc, (int)(seed + Math.Floor(t) * (j % 2 == 0 ? 7 : 3)) % 10, l, x, cy, w, h);
                    if (stepping) dc.Pop();
                }
            }
        }
        return phase == ScenePhase.Winner;
    }

    private static void Flip(DrawingContext dc, StageLayer layer, SceneTheme theme, double x, double y, double w, double h, double t)
    {
        bool light = theme == SceneTheme.Minimal;
        var face = StageArt.Ink(light ? "#061C3B" : "#201C2D");
        var l = light || theme == SceneTheme.Party ? layer with { Color = "#FBF3E8", Shadow = 0 } : layer;
        var rect = new Rect(x - w * .5, y - h * .59, w, h * 1.18);
        var phase = t % 1;
        var digit = (int)t % 10;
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
        Half(true, (digit + 1) % 10, 1);
        Half(false, digit, 1);
        if (phase < .5) Half(true, digit, 1 - phase * 2);
        else Half(false, (digit + 1) % 10, phase * 2 - 1);
        dc.DrawRectangle(Brushes.Black, null, new(rect.X, y - h * .006, w, h * .012));
        foreach (var side in new[] { -.46, .46 })
            dc.DrawRoundedRectangle(Brushes.Silver, null, new(x + side * w - w * .012, y - h * .04, w * .024, h * .08), 2, 2);
    }

    private static void Confetti(DrawingContext dc, SceneTheme theme, double seconds)
    {
        string[] palette = theme switch
        {
            SceneTheme.Premium => ["#FFF4CF", "#F8B554", "#FFF4A2"],
            SceneTheme.Neon => ["#16E8FF", "#FF44FC", "#8D66FF"],
            _ => ["#0D67FF", "#FF4068", "#FE6B24", "#1AC3B1"]
        };
        dc.PushOpacity(Math.Min(1, 3 - seconds));
        for (int i = 0; i < 126; i++)
        {
            double x = i * 583 % 1920 + 34 * Math.Sin(seconds * 3 + i);
            double y = (i * 101 + seconds * (196 + i * 7 % 249)) % 1160 - 40;
            if (x is > 150 and < 1770 && y is > 92 and < 945) continue;
            var size = 8 + i % 17;
            dc.PushTransform(new RotateTransform(i * 42 + seconds * 174, x, y));
            dc.DrawRectangle(StageArt.Ink(palette[i % palette.Length]), null, new Rect(x, y, size, size * .45));
            dc.Pop();
        }
        dc.Pop();
    }
}
