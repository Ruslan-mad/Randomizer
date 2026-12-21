using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Randomizer.Stage;

public sealed partial class SceneControl
{
    private readonly record struct Letter(GlyphRun Glyph, Point Center, double Width);
    private sealed record LetterLayout(DrawingGroup Whole, List<Letter> Letters, Rect Bounds)
    {
        private DrawingGroup? _cyan, _pink;
        public DrawingGroup Cyan => _cyan ??= Tint(StageArt.Ink("#CB00EEE8"));
        public DrawingGroup Pink => _pink ??= Tint(StageArt.Ink("#D5FF2F96"));

        private DrawingGroup Tint(Brush brush)
        {
            var group = new DrawingGroup();
            using (var ctx = group.Open())
                foreach (var letter in Letters) ctx.DrawGlyphRun(brush, letter.Glyph);
            group.Freeze();
            return group;
        }
    }
    private readonly record struct LetterKey(string Text, StageLayer Layer, Rect Area);
    private static readonly Dictionary<LetterKey, LetterLayout> LetterLayouts = [];
    private static readonly Queue<LetterKey> LetterOrder = [];
    private const int LetterLayoutLimit = 64;

    private static LetterLayout GetLetters(string text, Rect area, StageLayer layer, Brush ink)
    {
        var key = new LetterKey(text, layer, area);
        if (LetterLayouts.TryGetValue(key, out var saved)) return saved;
        var fitted = FitText(text, area, layer, ink, area.Height * .46, true);
        var whole = new DrawingGroup();
        using (var ctx = whole.Open()) ctx.DrawText(fitted, new Point(area.X, area.Y + (area.Height - fitted.Height) / 2));
        whole.Freeze();
        var letters = new List<Letter>();
        void Visit(Drawing drawing)
        {
            if (drawing is GlyphRunDrawing glyph) SplitRun(glyph.GlyphRun, letters);
            else if (drawing is DrawingGroup group)
                foreach (var child in group.Children) Visit(child);
        }
        Visit(whole);
        saved = new(whole, letters, whole.Bounds);
        if (LetterLayouts.Count == LetterLayoutLimit) LetterLayouts.Remove(LetterOrder.Dequeue());
        LetterOrder.Enqueue(key);
        LetterLayouts.Add(key, saved);
        return saved;
    }

    // Use the glyphs shaped by WPF, including fallback fonts, kerning and combined characters.
    private static void SplitRun(GlyphRun run, List<Letter> letters)
    {
        if (run.Characters == null || run.Characters.Count == 0) return;
        string chars = string.Concat(run.Characters);
        int[] starts = StringInfo.ParseCombiningCharacters(chars);
        double x = run.BaselineOrigin.X;
        int direction = (run.BidiLevel & 1) == 0 ? 1 : -1;
        int GlyphAt(int c) => c == chars.Length ? run.GlyphIndices.Count : run.ClusterMap?[c] ?? c;
        for (int i = 0; i < starts.Length; i++)
        {
            int from = GlyphAt(starts[i]);
            int end = i + 1 == starts.Length ? chars.Length : starts[i + 1];
            int to = GlyphAt(end);
            if (to <= from) continue;
            int length = to - from;
            var indices = new ushort[length];
            var advances = new double[length];
            Point[]? offsets = run.GlyphOffsets == null ? null : new Point[length];
            double width = 0;
            for (int j = 0; j < length; j++)
            {
                indices[j] = run.GlyphIndices[from + j];
                advances[j] = run.AdvanceWidths[from + j];
                if (offsets != null) offsets[j] = run.GlyphOffsets![from + j];
                width += advances[j];
            }
            if (!char.IsWhiteSpace(chars, starts[i]))
            {
                var origin = new Point(x, run.BaselineOrigin.Y);
                var part = new GlyphRun(run.GlyphTypeface, run.BidiLevel, run.IsSideways, run.FontRenderingEmSize,
                    run.PixelsPerDip, indices, origin, advances, offsets, null, null, null, null, run.Language);
                letters.Add(new(part, new Point(x + direction * width / 2, origin.Y - run.FontRenderingEmSize * .34), width));
            }
            x += width * direction;
        }
    }

    private static void DrawLetterEffect(DrawingContext dc, string label, Rect area, StageLayer layer,
        Brush ink, string effect, double phase)
    {
        var layout = GetLetters(label, area, layer, ink);
        double t = Math.Min(1, phase / .55);
        if (t >= 1 || layout.Letters.Count == 0)
        {
            dc.DrawDrawing(layout.Whole);
            return;
        }
        if (effect == "Неоновый сбой")
        {
            DrawGlitch(dc, layout, t);
            return;
        }
        int count = layout.Letters.Count;
        for (int i = 0; i < count; i++)
        {
            var letter = layout.Letters[i];
            double rank = count == 1 ? 0 : (double)i / (count - 1);
            double em = letter.Glyph.FontRenderingEmSize;
            if (effect == "Шифр")
            {
                if (i + 1 <= t * count) dc.DrawGlyphRun(ink, letter.Glyph);
                else DrawCipherSymbol(dc, ink, letter, i * 7 + (int)(t * 10));
                continue;
            }
            double delay = effect == "Буквопад" ? .26 * rank : .18 * ((i * 7) % 11) / 10;
            double local = Math.Clamp((t - delay) / (1 - delay), 0, 1);
            double tail = 1 - local;
            var transform = Matrix.Identity;
            if (effect == "Магнит")
            {
                int side = i % 2 == 0 ? -1 : 1;
                double travel = tail * tail * (1 - 2.4 * local);
                double dx = (layer.X + side * area.Width * .37 - letter.Center.X) * travel;
                double dy = Math.Sin(i * 2.1 + 1) * Math.Min(em, area.Height * .22) * travel;
                transform.RotateAt(side * (45 + i % 4 * 13) * travel, letter.Center.X, letter.Center.Y);
                transform.Translate(dx, dy);
            }
            else
            {
                double height = Math.Min(em * 1.18, area.Height * .33);
                double y = local < .6 ? -height * (1 - Math.Pow(local / .6, 2)) :
                    -height * .22 * Math.Abs(Math.Sin((local - .6) / .4 * Math.PI * 1.5)) * tail / .4;
                // Keep the first visible line in frame even at the beginning of a drop.
                y = Math.Max(y, Math.Min(0, area.Top + em * .44 - letter.Center.Y));
                double squash = .19 * Math.Max(0, 1 - Math.Abs(local - .6) / .10);
                transform.ScaleAt(1 + squash * .5, 1 - squash, letter.Center.X, letter.Glyph.BaselineOrigin.Y);
                transform.Translate(0, y);
            }
            dc.PushTransform(new MatrixTransform(transform));
            dc.DrawGlyphRun(ink, letter.Glyph);
            dc.Pop();
        }
    }

    private readonly record struct SymbolKey(GlyphTypeface Font, char Symbol);
    private static readonly Dictionary<SymbolKey, (Geometry Shape, Rect Bounds)> CipherSymbols = [];

    private static void DrawCipherSymbol(DrawingContext dc, Brush ink, Letter letter, int step)
    {
        const string alphabet = "ЖФШЛЗЯХ2469";
        var key = new SymbolKey(letter.Glyph.GlyphTypeface, alphabet[step % alphabet.Length]);
        if (!CipherSymbols.TryGetValue(key, out var symbol))
        {
            if (!key.Font.CharacterToGlyphMap.TryGetValue(key.Symbol, out ushort index))
            {
                dc.DrawGlyphRun(ink, letter.Glyph);
                return;
            }
            var shape = key.Font.GetGlyphOutline(index, 100, 100);
            shape.Freeze();
            if (CipherSymbols.Count >= 256) CipherSymbols.Clear();
            CipherSymbols[key] = symbol = (shape, shape.Bounds);
        }
        if (symbol.Bounds.IsEmpty) return;
        double scale = Math.Min(letter.Glyph.FontRenderingEmSize * .0088, Math.Max(1, letter.Width * .93) / Math.Max(1, symbol.Bounds.Width));
        var m = new Matrix(scale, 0, 0, scale, letter.Center.X - (symbol.Bounds.X + symbol.Bounds.Width / 2) * scale, letter.Glyph.BaselineOrigin.Y);
        dc.PushTransform(new MatrixTransform(m));
        dc.DrawGeometry(ink, null, symbol.Shape);
        dc.Pop();
    }

    private static void DrawGlitch(DrawingContext dc, LetterLayout layout, double t)
    {
        dc.DrawDrawing(layout.Whole);
        double em = layout.Letters[0].Glyph.FontRenderingEmSize;
        double shift = em * .13 * (1 - t);
        for (int band = 0; band < 3; band++)
        {
            double sweep = (band * .32 + t * .7) % 1;
            var clip = new Rect(layout.Bounds.Left - shift, layout.Bounds.Top + sweep * layout.Bounds.Height,
                layout.Bounds.Width + shift * 2, Math.Max(1, Math.Min(layout.Bounds.Height * .12, em * .16)));
            dc.PushClip(new RectangleGeometry(clip));
            for (int side = -1; side <= 1; side++)
            {
                double dx = shift * (band % 2 == 0 ? 1 : -1) * (.6 + side);
                dc.PushTransform(new TranslateTransform(dx, 0));
                if (side == 0) dc.DrawDrawing(layout.Whole);
                else
                {
                    dc.PushOpacity(1 - Smooth(t));
                    dc.DrawDrawing(side < 0 ? layout.Cyan : layout.Pink);
                    dc.Pop();
                }
                dc.Pop();
            }
            dc.Pop();
        }
    }
}
