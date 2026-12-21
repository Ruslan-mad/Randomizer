using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Randomizer.Stage;

public sealed partial class SceneControl
{
    // Preview and TV use the same scene coordinates. Reuse the stationary outline
    // while the light travels over it. Keep only the most recent candidate.
    [ThreadStatic] private static (string Label, Rect Area, StageLayer Layer, Geometry Outline)? waveCache;

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static void DrawTextSelection(DrawingContext dc, StageLayer layer, Brush ink,
        IReadOnlyList<SceneItem> candidates, string effect, double seconds, int speed)
    {
        var area = layer.Bounds;
        area.Inflate(-area.Width * .035, -area.Height * .025);
        dc.PushClip(new RectangleGeometry(area));
        double tick = seconds * speed;
        int index = (int)(Math.Floor(tick) % candidates.Count);
        double phase = tick - Math.Floor(tick);
        string label = candidates[index].Label;
        switch (effect)
        {
            case "Магнит":
            case "Буквопад":
            case "Шифр":
            case "Неоновый сбой":
                DrawLetterEffect(dc, label, area, layer, ink, effect, phase);
                break;
            case "Наплыв":
                // Fade the current candidate in, hold it, then dissolve into the next.
                double fade = candidates.Count == 1 ? 0 : Smooth((phase - .68) / .32);
                var zoom = 1 - .045 * (1 - Smooth(phase / .6));
                dc.PushOpacity(1 - fade);
                dc.PushTransform(new ScaleTransform(zoom, zoom, layer.X, layer.Y));
                ModeText(dc, label, area, layer, ink, area.Height * .48);
                dc.Pop();
                dc.Pop();
                if (fade > 0)
                {
                    dc.PushOpacity(fade);
                    ModeText(dc, candidates[(index + 1) % candidates.Count].Label, area, layer, ink, area.Height * .46);
                    dc.Pop();
                }
                break;
            case "Печатная машинка":
                DrawTypedName(dc, label, area, layer, ink, phase);
                break;
            case "Волна":
                double angle = tick * Math.Tau;

                var baseColor = StageArt.Ink(layer.Color).Color;
                bool dark = baseColor.R + baseColor.G + baseColor.B < 360;
                var shine = new LinearGradientBrush
                {
                    StartPoint = new Point(0, .35), EndPoint = new Point(1, .65),
                    MappingMode = BrushMappingMode.RelativeToBoundingBox
                };
                double crest = phase * 1.6 - .3;
                shine.GradientStops.Add(new(baseColor, crest - .3));
                shine.GradientStops.Add(new(dark ? Color.FromRgb(155, 21, 107) : Color.FromRgb(26, 201, 255), crest));
                shine.GradientStops.Add(new(baseColor, crest + .3));
                shine.Freeze();
                if (waveCache is not { } last || last.Label != label || last.Area != area || last.Layer != layer)
                {
                    var waveText = FitText(label, area, layer, ink, area.Height * .46, true);
                    var outline = waveText.BuildGeometry(new Point(area.X, area.Y + (area.Height - waveText.Height) / 2));
                    outline.Freeze();
                    waveCache = (label, area, layer, outline);
                }
                dc.PushTransform(new TranslateTransform(0, area.Height * .026 * Math.Sin(angle)));
                dc.DrawGeometry(shine, null, waveCache.Value.Outline);
                dc.Pop();
                break;
            default:
                // Advance at a constant rate. A long hold followed by a short hop looks jerky at high speeds.
                double travel = candidates.Count == 1 ? 0 : phase;
                for (int n = -1; n <= 2; n++)
                {
                    if (candidates.Count == 1 && n != 0) continue;
                    double position = n - travel, distance = Math.Abs(position);
                    if (distance > 1.48) continue;
                    var row = new Rect(area.X, layer.Y + (position * .39 - .23) * area.Height, area.Width, area.Height * .46);
                    dc.PushOpacity(Math.Max(.05, 1 - .73 * Math.Min(1.3, distance)));
                    string name = candidates[(index + n + candidates.Count) % candidates.Count].Label;
                    ModeText(dc, name, row, layer, ink, area.Height * (.28 - .14 * Math.Min(1, distance)));
                    dc.Pop();
                }
                break;
        }
        dc.Pop();
    }

    private static void DrawTypedName(DrawingContext dc, string label, Rect area, StageLayer layer, Brush ink, double phase)
    {
        int[] starts = StringInfo.ParseCombiningCharacters(label);
        if (starts.Length == 0) return;
        var text = FitText(label, area, layer, ink, area.Height * .46, true);
        var origin = new Point(area.X, area.Y + (area.Height - text.Height) / 2);
        int visible = Math.Min(starts.Length, 1 + (int)(phase * starts.Length / .57));
        int end = visible == starts.Length ? label.Length : starts[visible];
        if (end < label.Length)
        {
            var revealed = text.BuildHighlightGeometry(origin, 0, end);
            if (revealed == null) return;
            dc.PushClip(revealed);
            dc.DrawText(text, origin);
            dc.Pop();
        }
        else dc.DrawText(text, origin);
        if (phase > .77) return;
        int last = starts[visible - 1];
        var caret = text.BuildHighlightGeometry(origin, last, end - last)?.Bounds;
        if (caret is { IsEmpty: false } r)
            dc.DrawRectangle(ink, null, new Rect(r.Right + 1, r.Y + r.Height * .12, Math.Max(1, r.Height * .034), r.Height * .76));
    }}
