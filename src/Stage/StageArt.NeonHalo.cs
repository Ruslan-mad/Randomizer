using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Randomizer.Stage;

internal static partial class StageArt
{
    // At one pixel per DIP, a neon glyph is already about 340 pixels high.
    private const int HaloBudget = 16 * 1024 * 1024;
    private const int HaloLimit = 1024;
    private readonly record struct HaloKey(Geometry Geometry, double Radius, Color Color);
    private readonly record struct CachedHalo(ImageDrawing? Drawing, int Bytes);
    private readonly record struct HaloStyle(double Glow, double FontSize, string Color);
    private readonly record struct ObservedStyle(HaloStyle Style, long ChangedAt);
    private static readonly Dictionary<HaloKey, CachedHalo> NeonHalos = [];
    private static readonly Queue<HaloKey> HaloOrder = [];
    private static readonly Dictionary<Guid, ObservedStyle> ObservedHaloStyles = [];
    private static BlockingCollection<Action>? haloWork;
    private static bool haloPending;
    private static StageLayer? prewarmLayer;
    private static int prewarmDigit;
    private static int haloBytes;

    private static ImageDrawing? GetNeonHalo(Geometry geometry, StageLayer layer, double radius)
    {
        if (!double.IsFinite(radius) || radius <= 0 || radius > 100) return null;
        var brush = Ink(layer.GlowColor);
        var key = new HaloKey(geometry, radius, brush.Color);
        if (NeonHalos.TryGetValue(key, out var saved)) return saved.Drawing;
        var style = new HaloStyle(layer.Glow, layer.FontSize, layer.GlowColor);
        if (!StableHaloStyle(layer.Id, style) || haloPending) return null;

        QueueNeonHalo(key, brush, layer.Id, style);
        return null;
    }

    internal static void PrepareNeonDigits(SceneDesign design)
    {
        prewarmLayer = design.Layers.FirstOrDefault(layer =>
            layer.Kind == "Number" && layer.FontFamily == SceneDesign.NeonFont && layer.Glow > 0);
        prewarmDigit = 0;
        QueueNextPreparedHalo();
    }

    private static void QueueNextPreparedHalo()
    {
        if (haloPending || prewarmLayer is not { } layer) return;
        var style = new HaloStyle(layer.Glow, layer.FontSize, layer.GlowColor);
        var brush = Ink(layer.GlowColor);
        while (prewarmDigit < Digits.Neon.Length)
        {
            var glyph = Digits.Neon[prewarmDigit++];
            double radius = layer.Glow * (glyph.Bounds.Height / Math.Max(1, layer.FontSize * .7));
            if (!double.IsFinite(radius) || radius <= 0 || radius > 100) continue;
            var key = new HaloKey(glyph, radius, brush.Color);
            if (NeonHalos.ContainsKey(key)) continue;
            ObserveHaloStyle(layer.Id, new(style, 0));
            QueueNeonHalo(key, brush, layer.Id, style);
            break;
        }
    }

    private static void QueueNeonHalo(HaloKey key, SolidColorBrush brush, Guid layerId, HaloStyle style)
    {
        var vector = new DrawingGroup();
        using (var ctx = vector.Open()) DrawNeonHalo(ctx, key.Geometry, brush, key.Radius);
        vector.Freeze();

        var dispatcher = Dispatcher.CurrentDispatcher;
        // Only one miss can be rasterized at a time. Other draws use the vector halo.
        haloPending = true;
        if (!(haloWork ??= StartHaloWorker()).TryAdd(() =>
        {
            var entry = RasterizeNeonHalo(vector);
            dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                haloPending = false;
                if (ObservedHaloStyles.TryGetValue(layerId, out var observed) && observed.Style == style)
                    StoreNeonHalo(key, entry);
                QueueNextPreparedHalo();
            });
        })) haloPending = false;
    }

    private static void ObserveHaloStyle(Guid id, ObservedStyle observed)
    {
        if (ObservedHaloStyles.Count >= 48 && !ObservedHaloStyles.ContainsKey(id)) ObservedHaloStyles.Clear();
        ObservedHaloStyles[id] = observed;
    }

    private static bool StableHaloStyle(Guid id, HaloStyle style)
    {
        if (!ObservedHaloStyles.TryGetValue(id, out var previous))
        {
            ObserveHaloStyle(id, new(style, 0));
            return true;
        }
        if (previous.Style != style)
        {
            ObserveHaloStyle(id, new(style, Stopwatch.GetTimestamp()));
            return false;
        }
        return previous.ChangedAt == 0 || Stopwatch.GetElapsedTime(previous.ChangedAt).TotalMilliseconds >= 150;
    }

    private static BlockingCollection<Action> StartHaloWorker()
    {
        var requests = new BlockingCollection<Action>(1);
        var worker = new Thread(() =>
        {
            foreach (var request in requests.GetConsumingEnumerable()) request();
        }) { IsBackground = true, Name = "Neon halo" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return requests;
    }

    private static CachedHalo RasterizeNeonHalo(DrawingGroup vector)
    {
        try
        {
            var bounds = vector.Bounds;
            double left = Math.Floor(bounds.Left) - 2, top = Math.Floor(bounds.Top) - 2;
            double width = Math.Ceiling(bounds.Right) - left + 2, height = Math.Ceiling(bounds.Bottom) - top + 2;
            if (!(width > 0 && width <= HaloLimit && height > 0 && height <= HaloLimit)) return default;

            var drawable = new DrawingVisual();
            using (var ctx = drawable.RenderOpen())
            {
                ctx.PushTransform(new TranslateTransform(-left, -top));
                ctx.DrawDrawing(vector);
                ctx.Pop();
            }
            var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawable);
            bitmap.Freeze();
            var drawing = Freeze(new ImageDrawing(bitmap, new Rect(left, top, width, height)));
            return new(drawing, (int)(width * height) * 4);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException or ArgumentException or OutOfMemoryException)
        {
            // Keep the vector halo if WPF cannot rasterize this configuration.
            return default;
        }
    }

    private static void StoreNeonHalo(HaloKey key, CachedHalo entry)
    {
        bool evictedImage = false;
        while (HaloOrder.Count >= 48 || haloBytes + entry.Bytes > HaloBudget)
        {
            var oldest = HaloOrder.Dequeue();
            var removed = NeonHalos[oldest];
            NeonHalos.Remove(oldest);
            haloBytes -= removed.Bytes;
            evictedImage |= removed.Drawing != null;
        }
        // Paint drawings also hold references to the cached bitmaps.
        if (evictedImage) Paint.Clear();
        NeonHalos.Add(key, entry);
        HaloOrder.Enqueue(key);
        haloBytes += entry.Bytes;
    }
}
