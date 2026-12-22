using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckNeonHalo()
    {
        const int digit = 8;
        var layer = SceneDesign.BuiltIn(StageScene.Draw, SceneTheme.Neon).Layers.Single(l => l.Kind == "Number");
        var prewarm = layer with { Glow = 19, GlowColor = "#37D1AE", FontSize = 631 };
        var design = new SceneDesign(new(SceneTheme.Neon), [prewarm]);
        StageArt.PrepareNeonDigits(design);
        var pending = typeof(StageArt).GetField("haloPending", BindingFlags.Static | BindingFlags.NonPublic)!;
        Until(() => !(bool)pending.GetValue(null)!, "Десять цифр готовы после предварительного расчёта.");
        Check(Enumerable.Range(0, 10).All(n => FindNeonHalo(n, prewarm) is { IsFrozen: true }),
            "Штатная подготовка заполнила кэш до первого кадра.");

        var first = layer with { Glow = 14, GlowColor = "#1AD3B6", FontSize = 633, Stroke = 18, StrokeColor = "#2277CC" };
        var second = first with { Glow = 36, GlowColor = "#FFA266" };
        var none = first with { Glow = 0 };
        byte[] plainBefore = RenderNeonDigit(digit, none);
        byte[] vector = RenderNeonDigit(digit, first);
        var firstHalo = WaitForNeonHalo(digit, first);
        byte[] raster = RenderNeonDigit(digit, first);
        var secondHalo = WaitForNeonHalo(digit, second);

        Check(firstHalo.IsFrozen && firstHalo.ImageSource is BitmapSource && secondHalo.IsFrozen &&
              !ReferenceEquals(firstHalo, secondHalo),
            "Радиус 14 и изменённый радиус с новым цветом получают отдельные растровые ореолы.");
        Check(firstHalo.Rect.Width < secondHalo.Rect.Width && !raster.SequenceEqual(RenderNeonDigit(digit, second)),
            "Изменение радиуса и цвета меняет использованное свечение.");
        Check(!raster.SequenceEqual(vector) && ReferenceEquals(firstHalo, WaitForNeonHalo(digit, first)),
            "Готовый ореол заменяет векторный и повторно используется после возврата стиля.");
        Check(plainBefore.SequenceEqual(RenderNeonDigit(digit, none)), "При нулевом радиусе свечение отсутствует.");

        int opaqueFillPixels = 0, opaqueStrokePixels = 0;
        bool solidPixelsUnchanged = true;
        for (int i = 0; i < plainBefore.Length; i += 4)
        {
            if (plainBefore[i + 3] != 255) continue;
            bool fill = plainBefore[i] == 255 && plainBefore[i + 1] == 255 && plainBefore[i + 2] == 255;
            bool stroke = plainBefore[i] == 0xCC && plainBefore[i + 1] == 0x77 && plainBefore[i + 2] == 0x22;
            if (!fill && !stroke) continue;
            if (fill) opaqueFillPixels++;
            if (stroke) opaqueStrokePixels++;
            solidPixelsUnchanged &= plainBefore.AsSpan(i, 4).SequenceEqual(raster.AsSpan(i, 4));
        }
        Check(opaqueFillPixels > 100 && opaqueStrokePixels > 100 && solidPixelsUnchanged,
            "Непрозрачные части заливки и обводки совпадают с векторными.");
    }

    private static ImageDrawing WaitForNeonHalo(int digit, StageLayer layer)
    {
        ImageDrawing? halo = null;
        Until(() => (halo = FindNeonHalo(digit, layer)) != null, "Растровое свечение готово.");
        return halo!;
    }

    private static ImageDrawing? FindNeonHalo(int digit, StageLayer layer)
    {
        var request = typeof(StageArt).GetMethod("GetNeonHalo", BindingFlags.Static | BindingFlags.NonPublic)!;
        var glyph = Digits.Neon[digit];
        double radius = layer.Glow * (glyph.Bounds.Height / Math.Max(1, layer.FontSize * .7));
        return request.Invoke(null, [glyph, layer, radius]) as ImageDrawing;
    }

    private static byte[] RenderNeonDigit(int digit, StageLayer layer)
    {
        const int side = 280;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) StageArt.Digit(context, digit, layer, 140, 140, 180, 160);
        var output = new RenderTargetBitmap(side, side, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);
        var pixels = new byte[side * side * 4];
        output.CopyPixels(pixels, side * 4, 0);
        return pixels;
    }
}
