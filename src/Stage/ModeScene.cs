using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Randomizer.Stage;

public sealed partial class SceneControl
{
    private static bool DrawMode(DrawingContext dc, StageLayer layer, SceneFrame f)
    {
        var area = f.SessionSummary ? SummaryLayout.DisplayArea(layer) : layer.Bounds;
        var ink = StageArt.Ink(layer.Color);
        if (f.Phase == ScenePhase.Ready)
        {
            ModeText(dc, "?", area, layer, ink, area.Height * .72);
            return false;
        }
        bool running = f.Phase == ScenePhase.Running;
        var items = running ? f.Candidates : f.Results;
        if (items.Count == 0) return false;
        if (running && f.Kind != "Photos")
        {
            DrawTextSelection(dc, layer, ink, items, f.Animation, f.Seconds, f.TextSpeed);
            return false;
        }
        bool settle = !running && f.Kind != "Photos" && f.Settling && !f.SessionSummary && f.Seconds < SettleSeconds;
        if (settle)
        {
            double remaining = Math.Pow(1 - f.Seconds / SettleSeconds, 2);
            dc.PushTransform(new TranslateTransform(0, area.Height * .055 * remaining));
        }
        if (!running && f.Kind == "Teams")
        {
            DrawTeams(dc, layer, items, ink);
            if (settle) dc.Pop();
            return true;
        }

        int count = running ? 1 : items.Count;
        int cols = Math.Min(count, Math.Max(1, (int)Math.Ceiling(Math.Sqrt(count * area.Width / area.Height / 2.5))));
        if (f.SessionSummary)
            cols = f.SummaryColumns > 0
                ? Math.Min(f.SummaryColumns, count)
                : SummaryLayout.Plan(items, area.Width, area.Height, f.Kind == "Photos", f.ShowPhotoNames).Columns;
        int rows = (count + cols - 1) / cols;
        bool ready = true;
        double step = f.Seconds * 6;
        int index = (int)(step % items.Count);
        double fraction = step - Math.Floor(step);
        for (int i = 0; i < count; i++)
        {
            int inRow = Math.Min(cols, count - i / cols * cols);
            double w = area.Width / cols, h = area.Height / rows;
            var cell = new Rect(area.X + ((cols - inRow) * .5 + i % cols) * w, area.Y + i / cols * h, w, h);
            cell.Inflate(-w * (f.SessionSummary ? .07 : .025), -h * .025);
            dc.PushClip(new RectangleGeometry(cell));
            var item = items[running ? index : i];
            if (running && f.Animation == "Барабаны")
            {
                var reel = cell with { Height = cell.Height * .55 };
                dc.PushOpacityMask(ReelFade);
                for (int n = -1; n <= 2; n++)
                {
                    reel.Y = cell.Y + (cell.Height - reel.Height) / 2 + (n - fraction) * reel.Height;
                    DrawItem(dc, items[(index + n + items.Count) % items.Count], reel, layer, ink, f, count);
                }
                dc.Pop();
            }
            else
            {
                bool flip = running && f.Animation == "Перекидное табло";
                if (flip) dc.PushTransform(new ScaleTransform(1, .2 + .8 * Math.Sin(Math.PI * fraction), cell.X + w / 2, cell.Y + cell.Height / 2));
                bool reveal = running && f.Animation == "По разрядам";
                if (reveal)
                {
                    int length = Math.Clamp((int)(item.Label.Length * (.25 + fraction * .75)), 0, item.Label.Length);
                    if (length > 0 && char.IsHighSurrogate(item.Label[length - 1])) length--;
                    item = item with { Label = item.Label[..length] + "▌" };
                }
                ready &= DrawItem(dc, item, cell, layer, ink, f, count);
                if (flip) dc.Pop();
            }
            dc.Pop();
        }
        if (settle) dc.Pop();
        return !running && ready;
    }

    private static void DrawTeams(DrawingContext dc, StageLayer layer, IReadOnlyList<SceneItem> items, Brush ink)
    {
        var groups = items.GroupBy(x => x.Group ?? "Команда").Take(10).ToArray();
        int cols = groups.Length <= 4 ? groups.Length : (groups.Length + 1) / 2;
        int rows = (groups.Length + cols - 1) / cols;
        var area = layer.Bounds;
        double w = area.Width / cols, h = area.Height / rows;
        for (int i = 0; i < groups.Length; i++)
        {
            double x = area.X + i % cols * w, y = area.Y + i / cols * h;
            var members = groups[i].ToArray();
            int memberCols = Math.Min((members.Length + 12) / 13, Math.Max(1, (int)(w / 235)));
            int perCol = (members.Length + memberCols - 1) / memberCols;
            double header = Math.Min(82, h * .18), gap = Math.Min(16, h * .04);
            double line = Math.Max(.1, Math.Min(62, (h - header - gap) / perCol));
            y += (h - header - gap - line * perCol) / 2;
            if (i % cols > 0)
            {
                dc.PushOpacity(.25);
                dc.DrawLine(new Pen(ink, 1.5), new(x, y + header * .25), new(x, y + header + line * perCol));
                dc.Pop();
            }
            ModeText(dc, groups[i].Key, new(x + w * .06, y, w * .88, header), layer, ink, header * .76);
            y += header;
            dc.DrawLine(new Pen(ink, 2), new(x + w * .18, y), new(x + w * .82, y));
            for (int j = 0; j < members.Length; j++)
            {
                double mw = w * .88 / memberCols;
                ModeText(dc, members[j].Label, new(x + w * .06 + j / perCol * mw + 2, y + gap / 2 + j % perCol * line, Math.Max(1, mw - 4), line), layer, ink, line * .78);
            }
        }
    }

    private static bool DrawItem(DrawingContext dc, SceneItem item, Rect area, StageLayer layer, Brush ink, SceneFrame f, int count)
    {
        bool ready = true;
        string kind = f.Kind;
        if (kind == "Photos")
        {
            BitmapSource? photo = f.Phase == ScenePhase.Running ? null
                : GetPhoto(item.ImagePath, count == 1 ? 960 : count <= 10 ? 480 : 192, out ready);
            photo ??= f.Photos.GetPreview(item.ImagePath);
            if (photo != null)
            {
                double height = area.Height * (f.ShowPhotoNames ? .76 : 1);
                double scale = Math.Min(area.Width / photo.PixelWidth, height / photo.PixelHeight);
                double w = photo.PixelWidth * scale, h = photo.PixelHeight * scale;
                dc.DrawImage(photo, new(area.X + (area.Width - w) / 2, area.Y + (height - h) / 2, w, h));
                if (!f.ShowPhotoNames) return ready;
                area = new(area.X, area.Y + area.Height * .78, area.Width, area.Height * .22);
            }
            else if (!f.ShowPhotoNames)
            {
                ModeText(dc, "Фото недоступно", area, layer, ink, area.Height * .14);
                return ready;
            }
        }
        if (kind == "Prizes" && !string.IsNullOrWhiteSpace(item.Group))
        {
            bool summary = f.SessionSummary;
            double recipientTop = summary ? .61 : .65;
            double recipientHeight = summary ? .34 : .25;
            double recipientFont = summary ? .25 : .095;
            ModeText(dc, item.Group,
                new(area.X, area.Y + area.Height * recipientTop, area.Width, area.Height * recipientHeight),
                layer, ink, area.Height * recipientFont, false);
            area = new(area.X, area.Y + area.Height * (summary ? .04 : .12), area.Width,
                area.Height * (summary ? .54 : .52));
        }
        ModeText(dc, item.Label, area, layer, ink, area.Height * .63, kind != "Prizes");
        return ready;
    }

    private readonly record struct TextDrawingKey(string Label, Rect Area, StageLayer Layer, double Desired, bool SingleLine);
    private const int TextDrawingLimit = 128;
    private static readonly Dictionary<TextDrawingKey, DrawingGroup> TextDrawings = [];
    private static readonly Queue<TextDrawingKey> TextDrawingOrder = [];

    private static void ModeText(DrawingContext dc, string label, Rect area, StageLayer layer, Brush ink, double desired, bool preferSingleLine = true)
    {
        var key = new TextDrawingKey(label, area, layer, desired, preferSingleLine);
        if (!TextDrawings.TryGetValue(key, out var drawing))
        {
            var text = FitText(label, area, layer, ink, desired, preferSingleLine);
            drawing = new DrawingGroup();
            using (var ctx = drawing.Open())
                ctx.DrawText(text, new Point(area.X, area.Y + (area.Height - text.Height) / 2));
            drawing.Freeze();
            if (TextDrawings.Count >= TextDrawingLimit) TextDrawings.Remove(TextDrawingOrder.Dequeue());
            TextDrawings.Add(key, drawing);
            TextDrawingOrder.Enqueue(key);
        }
        // Emit glyph runs directly to preserve the original subpixel positioning.
        foreach (var child in drawing.Children)
        {
            if (child is GlyphRunDrawing glyph) dc.DrawGlyphRun(glyph.ForegroundBrush, glyph.GlyphRun);
            else dc.DrawDrawing(child);
        }
    }

    private static FormattedText FitText(string label, Rect area, StageLayer layer, Brush ink, double desired, bool preferSingleLine)
    {
        var family = layer.FontFamily switch { SceneDesign.GoldFont => "Georgia", SceneDesign.NeonFont => "Segoe UI", _ => layer.FontFamily };
        var font = new Typeface(new FontFamily(family), layer.Italic ? FontStyles.Italic : FontStyles.Normal,
            layer.Bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal);
        double size = Math.Clamp(Math.Min(desired, layer.FontSize * .8), 1, 1200);
        string longest = preferSingleLine && label.Length <= 32 ? label : label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).MaxBy(word => word.Length) ?? "";
        var measure = new FormattedText(longest, CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight, font, size, ink, 1);
        size = Math.Max(1, size * Math.Min(1, area.Width * .985 / Math.Max(1, measure.Width)));
        var text = new FormattedText(label, CultureInfo.GetCultureInfo("ru-RU"), FlowDirection.LeftToRight, font, size, ink, 1)
        { MaxTextWidth = Math.Max(1, area.Width), TextAlignment = TextAlignment.Center, Trimming = TextTrimming.None };
        while (text.Height > area.Height && size > 1)
        {
            size = Math.Max(1, size * .88);
            text.SetFontSize(size);
        }
        return text;
    }

    private static long photoBytes;
    private static BitmapSource? GetPhoto(string? path, int limit, out bool ready)
    {
        ready = true;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        var key = (path, limit);
        lock (PhotoGate)
        {
            if (PhotoCache.TryGetValue(key, out var cached)) return cached;
            ready = false;
            if (PhotoPending.Count >= 4 || !PhotoPending.Add(key)) return null;
        }
        var dispatcher = Dispatcher.CurrentDispatcher;
        _ = Task.Run(() =>
        {
            BitmapSource? image = null;
            try
            {
                using var stream = File.OpenRead(path);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                bool wide = frame.PixelWidth >= frame.PixelHeight;
                stream.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                if (wide) bitmap.DecodePixelWidth = Math.Min(limit, frame.PixelWidth);
                else bitmap.DecodePixelHeight = Math.Min(limit, frame.PixelHeight);
                bitmap.EndInit();
                bitmap.Freeze();
                image = bitmap;
            }
            // A codec failure must still clear the pending entry and notify both screens.
            catch (Exception) { image = null; }
            lock (PhotoGate)
            {
                PhotoPending.Remove(key);
                PhotoCache[key] = image;
                PhotoOrder.Enqueue(key);
                photoBytes += 4L * (image?.PixelWidth ?? 0) * (image?.PixelHeight ?? 0);
                while (PhotoOrder.Count > 128 || photoBytes > 48L * 1024 * 1024)
                    if (PhotoCache.Remove(PhotoOrder.Dequeue(), out var old) && old != null)
                        photoBytes -= 4L * old.PixelWidth * old.PixelHeight;
            }
            dispatcher.BeginInvoke(() => PhotosReady?.Invoke());
        });
        return null;
    }
}
