using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Randomizer.Stage;

internal static partial class StageArt
{
    internal static readonly Rect Board = new(0, 0, 1920, 1080);
    private static readonly Dictionary<SceneTheme, BitmapSource> Backgrounds = [];
    private static readonly Dictionary<string, SolidColorBrush> BrushesByColor = [];
    private static readonly Dictionary<(string Text, string Font, bool Bold, bool Italic, double Tracking, double Line, int Align), Geometry> Shapes = [];
    private static readonly Dictionary<(StageLayer, Geometry, bool RasterHalo), DrawingGroup> Paint = [];
    private static readonly Brush Gold = Freeze(new LinearGradientBrush(new GradientStopCollection {
        new(Color.FromRgb(255,235,156), 0), new(Color.FromRgb(255,248,203), .28),
        new(Color.FromRgb(255,232,159), .45), new(Color.FromRgb(221,162,77), .63),
        new(Color.FromRgb(255,237,157), .87), new(Color.FromRgb(255,214,129), 1)
    }, 70));
    private static readonly Geometry Star = Freeze(Geometry.Parse("M100,0 C110,90 110,90 200,100 C110,110 110,110 100,200 C90,110 90,110 0,100 C90,90 90,90 100,0Z"));
    private static T Freeze<T>(T value) where T : Freezable { value.Freeze(); return value; }

    internal static SolidColorBrush Ink(string color)
    {
        if (BrushesByColor.TryGetValue(color, out var saved)) return saved;
        if (BrushesByColor.Count > 128) BrushesByColor.Clear();
        try { return BrushesByColor[color] = Freeze(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color))); }
        catch (Exception) { return Brushes.White; }
    }

    internal static void Background(DrawingContext dc, AppearanceController control, StageStyle style)
    {
        if (!style.Visible) return;
        var fallback = style.Theme switch
        {
            SceneTheme.Minimal => "#FBF3E8", SceneTheme.Neon => "#07062C",
            SceneTheme.Party => "#FFE200", _ => "#000000"
        };
        Brush basis = style.Background switch
        {
            Backdrop.Solid => Ink(style.Color),
            Backdrop.Gradient => new LinearGradientBrush(Ink(style.Color).Color, Ink(style.EndColor).Color, 90),
            _ => Ink(fallback)
        };
        dc.DrawRectangle(basis, null, Board);
        if (style.Background == Backdrop.Image && style.File != null)
        {
            try
            {
                var image = control.Image(style.File);
                dc.DrawImage(image, MediaBounds(image.PixelWidth, image.PixelHeight, style));
            }
            catch (Exception) { /* Ошибки файлов сообщает редактор при проверке оформления. */ }
        }
        else if (control.Player(style) is { NaturalVideoWidth: > 0 } player)
            dc.DrawVideo(player, MediaBounds(player.NaturalVideoWidth, player.NaturalVideoHeight, style));
        else if (style.Background is Backdrop.Theme or Backdrop.Video && style.Theme != SceneTheme.Minimal)
        {
            if (!Backgrounds.TryGetValue(style.Theme, out var background))
            {
                var uri = new Uri($"pack://application:,,,/Stage;component/Assets/{style.Theme}.png");
                background = Freeze(new BitmapImage(uri));
                Backgrounds.Add(style.Theme, background);
            }
            dc.DrawImage(background, Board);
        }
        if (style.Dim <= 0) return;
        dc.PushOpacity(Math.Clamp(style.Dim, 0, 1));
        dc.DrawRectangle(Brushes.Black, null, Board);
        dc.Pop();
    }

    private static readonly Dictionary<Geometry, Rect> GeometryBounds = [];
    private static Rect BoundsOf(Geometry geometry)
    {
        if (!geometry.IsFrozen) return geometry.Bounds;
        if (GeometryBounds.TryGetValue(geometry, out var bounds)) return bounds;
        if (GeometryBounds.Count >= 256) GeometryBounds.Clear();
        return GeometryBounds[geometry] = geometry.Bounds;
    }

    internal static Rect MediaBounds(double width, double height, StageStyle style)
    {
        var bounds = Fit(width, height, Board, style.Cover);
        bounds.Offset(style.OffsetX, style.OffsetY);
        return bounds;
    }

    internal static Rect Fit(double width, double height, Rect bounds, bool cover = false)
    {
        var scale = cover ? Math.Max(bounds.Width / width, bounds.Height / height) : Math.Min(bounds.Width / width, bounds.Height / height);
        return new Rect(bounds.X + (bounds.Width - width * scale) / 2, bounds.Y + (bounds.Height - height * scale) / 2,
            width * scale, height * scale);
    }

    internal static void Label(DrawingContext dc, AppearanceController control, StageLayer layer)
    {
        if (layer.Kind == "Logo" && !string.IsNullOrEmpty(layer.Text))
        {
            try { dc.DrawImage(control.Image(layer.Text), layer.Bounds); }
            catch (Exception) { /* При недоступном логотипе сохраняем остальные слои. */ }
            return;
        }
        var shape = layer.Kind == "Logo" ? Star : Shape(layer.Text, layer);
        var b = BoundsOf(shape);
        if (b.IsEmpty || b.Width <= 0 || b.Height <= 0) return;
        var fit = Fit(b.Width, b.Height, layer.Bounds);
        var k = layer.Kind == "Logo" ? fit.Height / b.Height : Math.Min(layer.FontSize / 700, fit.Height / b.Height);
        var x = layer.X + layer.Align * (layer.Width - b.Width * k) / 2;
        Draw(dc, shape, layer, x, layer.Y, k * b.Width, k * b.Height);
    }

    private static Geometry Shape(string text, StageLayer layer)
    {
        var tracking = layer.Tracking / layer.FontSize * 700;
        var key = (text, layer.FontFamily, layer.Bold, layer.Italic, tracking, layer.LineHeight, layer.Align);
        if (Shapes.TryGetValue(key, out var shape)) return shape;
        if (Shapes.Count > 300) Shapes.Clear();
        var font = new Typeface(new FontFamily(layer.FontFamily), layer.Italic ? FontStyles.Italic : FontStyles.Normal,
            layer.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        var y = 0d;
        foreach (var line in text.Replace("\r", "").Split('\n'))
        {
            var lineGroup = new GeometryGroup { FillRule = FillRule.Nonzero };
            double x = 0;
            var parts = tracking == 0 ? [line] : TextElements(line);
            foreach (var part in parts)
            {
                var ft = new FormattedText(part, CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight,
                    font, 700, Brushes.White, 1);
                lineGroup.Children.Add(ft.BuildGeometry(new Point(x, y)));
                x += ft.WidthIncludingTrailingWhitespace + tracking;
            }
            lineGroup.Transform = new TranslateTransform(-(layer.Align + 1) * (x - tracking) / 2, 0);
            group.Children.Add(lineGroup);
            y += 700 * layer.LineHeight;
        }
        return Shapes[key] = Freeze(group);
    }

    private static IEnumerable<string> TextElements(string line)
    {
        var iterator = StringInfo.GetTextElementEnumerator(line);
        while (iterator.MoveNext()) yield return iterator.GetTextElement();
    }

    internal static void Digit(DrawingContext dc, int digit, StageLayer layer, double x, double y, double w, double h)
    {
        var g = layer.FontFamily switch
        {
            SceneDesign.GoldFont => Digits.Classic[digit],
            SceneDesign.NeonFont => Digits.Neon[digit],
            _ => Shape(digit.ToString(CultureInfo.InvariantCulture), layer with { Tracking = 0 })
        };

        var bounds = BoundsOf(g);
        if (bounds.IsEmpty || bounds.Height < .01) return;
        var width = Math.Min(w, h * bounds.Width / bounds.Height * (layer.FontFamily == SceneDesign.NeonFont ? 1.07 : 1.2));
        if (layer.FontFamily == SceneDesign.GoldFont) width = digit == 1 ? w * .72 : w;
        if (layer.FontFamily == SceneDesign.NeonFont) width = digit == 1 ? w * .62 : w;
        Draw(dc, g, layer, x, y, width, h, layer.FontFamily == SceneDesign.NeonFont);
    }

    private static void Draw(DrawingContext dc, Geometry geometry, StageLayer layer, double x, double y, double w, double h, bool neonDigit = false)
    {
        var b = BoundsOf(geometry);
        if (w <= 0 || h <= 0 || b.Width <= 0 || b.Height <= 0) return;
        var unit = b.Height / Math.Max(1, layer.FontSize * .7);
        var rasterHalo = neonDigit && layer.Glow > 0
            ? GetNeonHalo(geometry, layer, layer.Glow * unit) : null;
        var key = (layer, geometry, rasterHalo != null);
        if (!Paint.TryGetValue(key, out var art))
        {
            if (Paint.Count > 240) Paint.Clear();
            art = new DrawingGroup();
            using (var ctx = art.Open())
            {
                Brush fill = layer.Gold ? Gold : layer.EndColor == null ? Ink(layer.Color) :
                    new LinearGradientBrush(Ink(layer.Color).Color, Ink(layer.EndColor).Color, 90);
                if (layer.Shadow > 0)
                {
                    var offset = layer.Shadow * unit;
                    ctx.PushTransform(new TranslateTransform(offset, offset));
                    if (layer.ShadowBlur > 0) Halo(ctx, geometry, Ink(layer.ShadowColor), layer.ShadowBlur * unit);
                    ctx.DrawGeometry(Ink(layer.ShadowColor), null, geometry);
                    ctx.Pop();
                }
                if (rasterHalo != null) ctx.DrawDrawing(rasterHalo);
                else if (layer.Glow > 0)
                {
                    if (layer.FontFamily == SceneDesign.NeonFont)
                        DrawNeonHalo(ctx, geometry, Ink(layer.GlowColor), layer.Glow * unit);
                    else
                        Halo(ctx, geometry, Ink(layer.GlowColor), layer.Glow * unit);
                }
                var border = layer.Stroke > 0 ? new Pen(Ink(layer.StrokeColor), layer.Stroke * unit) { LineJoin = PenLineJoin.Round } : null;
                ctx.DrawGeometry(fill, border, geometry);
            }
            Paint[key] = Freeze(art);
        }
        var kx = w / b.Width;
        var ky = h / b.Height;
        dc.PushTransform(new MatrixTransform(kx, 0, 0, ky, x - w / 2 - kx * b.Left, y - h / 2 - ky * b.Top));
        dc.DrawDrawing(art);
        dc.Pop();
    }

    private static void DrawNeonHalo(DrawingContext dc, Geometry geometry, Brush brush, double radius)
    {
        dc.PushTransform(new TranslateTransform(8, 5));
        Halo(dc, geometry, Ink("#BD00FF"), radius * 1.35);
        dc.Pop();
        dc.PushTransform(new TranslateTransform(-7, -3));
        Halo(dc, geometry, brush, radius);
        dc.Pop();
    }

    private static void Halo(DrawingContext dc, Geometry shape, Brush brush, double radius)
    {
        for (var i = 7; i >= 1; i--)
        {
            dc.PushOpacity(.35 / i);
            dc.DrawGeometry(null, new Pen(brush, i * radius / 2) { LineJoin = PenLineJoin.Round }, shape);
            dc.Pop();
        }
    }
}
