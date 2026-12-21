using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace Randomizer.Stage;

/// <summary>Decodes a bounded set of immutable photo previews for the live scene.</summary>
public sealed class PhotoPreloader
{
    private const int MaxDimension = 400;
    private const int ParallelDecodes = 3;
    private readonly object gate = new();
    private readonly Dictionary<string, BitmapSource> previews = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> active = new(StringComparer.OrdinalIgnoreCase);
    private long generation;

    /// <summary>Returns a ready preview, or null until that path has finished decoding.</summary>
    public BitmapSource? GetPreview(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string key;
        try { key = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
        lock (gate) return active.Contains(key) && previews.TryGetValue(key, out var image) ? image : null;
    }

    /// <summary>
    /// Replaces the active set and decodes its missing previews. Returns paths that failed to decode.
    /// Images removed from the set are released before decoding starts.
    /// </summary>
    public async Task<IReadOnlyList<string>> PreloadAsync(IEnumerable<string?> paths, CancellationToken cancellationToken = default,
        IProgress<(int Completed, int Total)>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            try { requested.Add(Path.GetFullPath(path)); }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        }

        long run;
        string[] missing;
        lock (gate)
        {
            run = ++generation;
            active = requested;
            foreach (var stale in previews.Keys.Where(key => !requested.Contains(key)).ToArray()) previews.Remove(stale);
            missing = requested.Where(key => !previews.ContainsKey(key)).ToArray();
        }

        using var slots = new SemaphoreSlim(ParallelDecodes, ParallelDecodes);
        var failed = new ConcurrentBag<string>();
        int completed = 0;
        var work = missing.Select(async path =>
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                BitmapSource? image = await Task.Run(() => Decode(path), cancellationToken).ConfigureAwait(false);
                if (image == null) { failed.Add(path); return; }
                lock (gate)
                {
                    if (run == generation && active.Contains(path)) previews[path] = image;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                or ArgumentException or InvalidOperationException or FormatException or OverflowException or COMException)
            { failed.Add(path); }
            finally
            {
                slots.Release();
                progress?.Report((Interlocked.Increment(ref completed), missing.Length));
            }
        });
        await Task.WhenAll(work).ConfigureAwait(false);
        return failed.ToArray();
    }

    private static BitmapSource? Decode(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int width = frame.PixelWidth;
        int height = frame.PixelHeight;
        if (width <= 0 || height <= 0) return null;
        bool landscape = width >= height;
        int sourceLongSide = landscape ? width : height;
        int decodeLongSide = Math.Min(MaxDimension, sourceLongSide);
        var image = new BitmapImage();
        stream.Position = 0;
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        if (landscape) image.DecodePixelWidth = decodeLongSide;
        else image.DecodePixelHeight = decodeLongSide;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image.PixelWidth > 0 && image.PixelHeight > 0 ? image : null;
    }
}
