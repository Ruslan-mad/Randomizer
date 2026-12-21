using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckModeScenes(AppearanceController controller, SceneControl preview, SceneControl tv, string root)
    {
        var f = controller.Frame;
        f.Kind = "Names";
        foreach (var theme in Enum.GetValues<SceneTheme>())
        {
            controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, theme));
            f.Results = [new("Екатерина Волкова")];
            Save(Render(preview, 1920, 1080), $"mode-name-{theme}");
        }
        f.Kind = "Teams";
        string[] names = ["Ирина", "Антон", "Олег", "Мария", "Нина", "Лев", "Михаил", "Вера"];
        string[] surnames = ["Ким", "Ткачук", "Гринько", "Шевченко", "Бондаренко", "Дорошенко", "Бойко", "Франко", "Петренко", "Руденко", "Коваленко", "Гнатюк", "Макаренко"];
        foreach (int total in new[] { 32, 100 })
        {
            int groups = total == 32 ? 4 : 10;
            f.Results = Enumerable.Range(0, total).Select(i => new SceneItem($"{names[i % names.Length]} {surnames[i / names.Length]}", Group: $"Команда {i % groups + 1}")).ToArray();
            Save(Render(preview, 1920, 1080), $"mode-teams-{total}");
        }
        f.Kind = "Names";
        f.Results = [new("Александра Владимировна из команды молодых исследователей Северного университета")];
        Save(Render(preview, 1920, 1080), "mode-long");
        f.Phase = ScenePhase.Ready;
        var ready = Pixels(Render(preview, 640, 360));
        f.Candidates = [new("Мария"), new("Виктор"), new("Алиса")];
        Check(ready.SequenceEqual(Pixels(Render(preview, 640, 360))), "Ready скрывает состав списка.");
        f.Phase = ScenePhase.Running;
        f.Seconds = .11;
        var variants = new List<byte[]>();
        foreach (var animation in new[] { "Перебор", "Барабаны", "По разрядам", "Перекидное табло" })
        {
            f.Animation = animation;
            var bytes = Pixels(Render(preview, 640, 360));
            Check(variants.All(other => !other.SequenceEqual(bytes)) && bytes.SequenceEqual(Pixels(Render(tv, 640, 360))), animation + " для списка синхронна и отличается от остальных.");
            variants.Add(bytes);
        }

        // A synthetic portrait exercises decoding and invalidation on both live controls.
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "scene-portrait.png");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Teal, null, new Rect(0, 0, 300, 360));
            dc.DrawEllipse(Brushes.LightCyan, null, new Point(150, 125), 62, 62);
            dc.DrawEllipse(Brushes.LightCyan, null, new Point(150, 335), 115, 123);
        }
        var image = new RenderTargetBitmap(300, 360, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(path)) encoder.Save(stream);
        f.Kind = "Photos";
        f.Results = [new("Мария Соколова", path)];
        f.Phase = ScenePhase.Winner;
        var panel = new StackPanel();
        var a = new SceneControl(controller) { Width = 320, Height = 180 };
        var b = new SceneControl(controller) { Width = 320, Height = 180 };
        panel.Children.Add(a);
        panel.Children.Add(b);
        int shownA = 0, shownB = 0;
        a.WinnerRendered += () => shownA++;
        b.WinnerRendered += () => shownB++;
        var host = new Window { Content = panel, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
        host.Show();
        try
        {
            var timer = Stopwatch.StartNew();
            while ((shownA == 0 || shownB == 0) && timer.Elapsed.TotalSeconds < 5)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
            Check(shownA > 0 && shownB > 0, "Оба экрана подтвердили загрузку фото.");
            var portrait = Render(tv, 1920, 1080);
            Save(portrait, "mode-photo");
            var pixels = Pixels(portrait);
            Check(Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i*4] == 128 && pixels[i*4+1] == 128 && pixels[i*4+2] == 0) > 500, "На сцене видны пиксели загруженного фото.");
        }
        finally { host.Close(); }
        controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, SceneTheme.Premium));
    }
}
