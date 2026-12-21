using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private sealed class CancelAfterFirst(CancellationTokenSource source) : IProgress<(int Completed, int Total)>
    {
        public void Report((int Completed, int Total) value)
        {
            if (value.Completed == 1) source.Cancel();
        }
    }

    private static void CheckPhotoPreloader(AppearanceController controller, SceneControl tv, string root)
    {
        var clock = Stopwatch.StartNew();
        var directory = Directory.CreateDirectory(Path.Combine(root, "photo-stress"));
        var photos = Enumerable.Range(0, 100).Select(i =>
        {
            string[] extensions = ["jpg", "png", "gif", "bmp", "tiff"];
            int longSide = i < 10 ? 521 : 95 + i;
            int shortSide = longSide * 2 / 3;
            int w = i % 2 == 0 ? longSide : shortSide, h = i % 2 == 0 ? shortSide : longSide;
            var color = Color.FromRgb((byte)(30 + i % 5 * 42), (byte)(30 + i / 5 % 5 * 42), (byte)(30 + i / 25 * 54));
            var path = Path.Combine(directory.FullName, $"photo-{i}.{extensions[i % 5]}");
            var palette = new BitmapPalette([color, Colors.Black]);
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Indexed8, palette, new byte[w * h], w);
            BitmapEncoder encoder = (i % 5) switch
            {
                0 => new JpegBitmapEncoder { QualityLevel = 95 }, 1 => new PngBitmapEncoder(),
                2 => new GifBitmapEncoder(), 3 => new BmpBitmapEncoder(), _ => new TiffBitmapEncoder()
            };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return (Path: path, Width: w, Height: h, Color: color);
        }).ToArray();

        var f = controller.Frame;
        var cache = f.Photos;
        var paths = photos.Select(p => p.Path).ToArray();
        using (var cancellation = new CancellationTokenSource())
        {
            try
            {
                cache.PreloadAsync(paths, cancellation.Token, new CancelAfterFirst(cancellation)).GetAwaiter().GetResult();
                throw new InvalidOperationException("Предзагрузка 100 фотографий проигнорировала отмену.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        Check(cache.PreloadAsync(paths).GetAwaiter().GetResult().Count == 0, "После отмены загрузились все 100 фото.");

        bool Matches(byte[] pixel, Color color) => Math.Abs(pixel[0] - color.B) <= 5 &&
            Math.Abs(pixel[1] - color.G) <= 5 && Math.Abs(pixel[2] - color.R) <= 5;
        long bytes = 0;
        f.Kind = "Photos";
        f.ShowPhotoNames = false;
        f.Animation = "Перебор";
        f.Candidates = paths.Select(path => new SceneItem("Скрытая подпись", path)).ToArray();
        f.Phase = ScenePhase.Running;
        var layer = controller.Design(StageScene.Draw).Layers.Single(l => l.Kind == "Number");
        var stageCenter = new Int32Rect((int)(layer.X / 8), (int)(layer.Y / 8), 1, 1);
        for (int i = 0; i < photos.Length; i++)
        {
            var photo = photos[i];
            var preview = cache.GetPreview(photo.Path) ?? throw new InvalidOperationException($"Пропущено превью: {photo.Path}");
            double scale = Math.Min(1, 400d / Math.Max(photo.Width, photo.Height));
            if (!preview.IsFrozen || Math.Abs(preview.PixelWidth - photo.Width * scale) > 1 ||
                Math.Abs(preview.PixelHeight - photo.Height * scale) > 1 || Math.Max(preview.PixelWidth, preview.PixelHeight) > 400)
                throw new InvalidOperationException($"Неверный размер или состояние превью: {photo.Path}");
            bytes += (long)preview.PixelWidth * preview.PixelHeight * 4;
            var pixel = new byte[4];
            var rgba = new FormatConvertedBitmap(preview, PixelFormats.Bgra32, null, 0);
            rgba.CopyPixels(new Int32Rect(preview.PixelWidth / 2, preview.PixelHeight / 2, 1, 1), pixel, 4, 0);
            if (!Matches(pixel, photo.Color)) throw new InvalidOperationException($"Перепутано превью: {photo.Path}");
            f.Seconds = (i + .5) / 6;
            Render(tv, 240, 135).CopyPixels(stageCenter, pixel, 4, 0);
            if (!Matches(pixel, photo.Color)) throw new InvalidOperationException($"В прокрутке не видно фото: {photo.Path}");
            using var exclusive = File.Open(photo.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        Check(bytes <= 64L * 1024 * 1024, $"100 фото проверены на сцене и в кеше. Объём пикселей при 32 bpp — {bytes / 1048576d:F1} МиБ.");

        string damaged = Path.Combine(directory.FullName, "damaged.png"), missing = Path.Combine(directory.FullName, "missing.jpg");
        File.WriteAllBytes(damaged, [1, 2, 3, 4]);
        var failed = cache.PreloadAsync([paths[^1], damaged, missing]).GetAwaiter().GetResult();
        Check(failed.ToHashSet().SetEquals([damaged, missing]) && cache.GetPreview(damaged) == null && cache.GetPreview(missing) == null &&
            paths.SkipLast(1).All(path => cache.GetPreview(path) == null) && cache.GetPreview(paths[^1]) != null,
            "Смена набора освобождает старые фото и сообщает о битом и отсутствующем файлах.");
        f.Results = [new SceneItem("Скрытое имя", damaged)];
        f.Phase = ScenePhase.Winner;
        int confirmed = 0;
        void OnRendered() => confirmed++;
        tv.WinnerRendered += OnRendered;
        try
        {
            var wait = Stopwatch.StartNew();
            while (confirmed == 0 && wait.Elapsed.TotalSeconds < 3)
            {
                Render(tv, 240, 135);
                Thread.Sleep(10);
            }
            Check(confirmed > 0, "Повреждённое фото победителя подтверждено после перехода к резервному отображению.");
            var damagedFrame = Pixels(Render(tv, 240, 135));
            f.Results = [new SceneItem("Другая подпись")];
            Check(damagedFrame.SequenceEqual(Pixels(Render(tv, 240, 135))), "При ошибке декодирования фото сцена показывает сообщение и скрывает подпись.");
        }
        finally { tv.WinnerRendered -= OnRendered; }
        cache.PreloadAsync([]).GetAwaiter().GetResult();
        Directory.Delete(directory.FullName, true);
        f.ShowPhotoNames = true;
        Console.WriteLine($"TIME  Стресс-тест предзагрузки фото: {clock.Elapsed.TotalSeconds:F2} с.");
    }
}
