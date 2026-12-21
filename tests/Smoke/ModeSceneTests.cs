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
        string[] teamNames = ["Искра", "Орбита", "Маяк", "Комета"];
        foreach (int total in new[] { 32, 100 })
        {
            int groups = total == 32 ? 4 : 10;
            f.Results = Enumerable.Range(0, total).Select(i => new SceneItem($"{names[i % names.Length]} {surnames[i / names.Length]}", Group: total == 32 ? teamNames[i % groups] : $"Команда {i % groups + 1}")).ToArray();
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
        f.Candidates = [new("Мария Соколова"), new("Виктор Орлов"), new("Алиса Лебедева")];
        f.TextSpeed = 5;
        f.Seconds = .25;
        var variants = new List<byte[]>();
        foreach (var animation in Randomizer.Core.DrawAnimations.Text)
        {
            f.Animation = animation;
            var bytes = Pixels(Render(preview, 640, 360));
            Check(variants.All(other => !other.SequenceEqual(bytes)) && bytes.SequenceEqual(Pixels(Render(tv, 640, 360))), animation + " для списка синхронна и отличается от остальных.");
            variants.Add(bytes);
            Save(Render(preview, 1920, 1080), $"text-effect-{variants.Count}");
        }
        foreach (var animation in Randomizer.Core.DrawAnimations.Text)
        {
            f.Animation = animation;
            f.TextSpeed = 5; f.Seconds = .45;
            var sameA = Pixels(Render(preview, 640, 360));
            Check(sameA.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{animation}: предпросмотр и ТВ синхронизированы на 5/с.");
            f.TextSpeed = 10; f.Seconds = .225;
            var sameB = Pixels(Render(preview, 640, 360));
            Check(sameA.SequenceEqual(sameB), $"{animation}: одинаковые tick дают одинаковую фазу при разном времени и скорости.");
            Check(sameB.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{animation}: предпросмотр и ТВ синхронизированы на 10/с.");
            f.Seconds = .45;
            Check(!sameA.SequenceEqual(Pixels(Render(preview, 640, 360))), $"{animation}: смена скорости меняет кадр прокрутки.");
            f.TextSpeed = 1; f.Seconds = .25;
            var slow = Pixels(Render(preview, 640, 360));
            Check(slow.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{animation}: скорость 1/с синхронна на предпросмотре и ТВ.");
            f.TextSpeed = 12;
            var fast = Pixels(Render(preview, 640, 360));
            Check(fast.SequenceEqual(Pixels(Render(tv, 640, 360))) && !slow.SequenceEqual(fast),
                $"{animation}: скорость 12/с синхронна и меняет кадр.");
        }

        f.Phase = ScenePhase.Running;
        f.Candidates = [new("Екатерина-Смирнова 👩‍🔬 из команды Северного университета")];
        f.TextSpeed = 1;
        f.Seconds = 0;
        foreach (var animation in Randomizer.Core.DrawAnimations.Text.Take(4))
        {
            f.Animation = animation;
            f.TextSpeed = 5; f.Seconds = .25;
            f.Candidates = [];
            var noCandidate = Pixels(Render(tv, 640, 360));
            f.Candidates = [new("Екатерина-Смирнова 👩‍🔬 из команды Северного университета")];
            var firstCandidate = Pixels(Render(tv, 640, 360));
            Check(!noCandidate.SequenceEqual(firstCandidate), $"{animation}: первый кадр сразу показывает сложное имя без пустого кадра.");
            f.TextSpeed = 12;
            var fastComplex = Pixels(Render(tv, 640, 360));
            Check(!noCandidate.SequenceEqual(fastComplex), $"{animation}: сложное имя отображается на скорости 12/с без пустого кадра.");
        }
        f.Phase = ScenePhase.Winner;
        f.Results = [new("Екатерина-Смирнова 👩‍🔬 из команды Северного университета")];
        var finalName = Pixels(Render(tv, 640, 360));
        f.Results = [new("Другое имя")];
        Check(!finalName.SequenceEqual(Pixels(Render(tv, 640, 360))), "Финальное имя отображается в текстовом результате.");

        f.Animation = "Печатная машинка";
        f.Phase = ScenePhase.Running;
        f.TextSpeed = 5;
        f.Candidates = [new("👩‍🔬Анна")];
        f.Seconds = .01;
        var firstGlyph = Pixels(Render(tv, 640, 360));
        f.Seconds = .02;
        Check(firstGlyph.SequenceEqual(Pixels(Render(tv, 640, 360))), "Составной emoji проявляется целиком.");
        f.Seconds = .3;
        Check(!firstGlyph.SequenceEqual(Pixels(Render(tv, 640, 360))), "Однословный вариант проявляется постепенно.");
        var original = controller.Design(StageScene.Draw);
        var number = original.Layers.First(l => l.Kind == "Number");
        controller.SetLayer(StageScene.Draw, number with { X = 790, Y = 590, Width = 700, Height = 300, FontSize = 100, FontFamily = "Georgia" });
        int confirmed = 0;
        tv.WinnerRendered += () => confirmed++;
        foreach (var kind in new[] { "Names", "Tickets", "Weighted", "Teams", "Prizes" })
        {
            f.Kind = kind;
            f.Phase = ScenePhase.Running;
            f.Results = [new("Билет 0007", Group: "Команда А")];
            f.Phase = ScenePhase.Winner;
            int before = confirmed;
            var first = Pixels(Render(tv, 640, 360));
            Check(confirmed == before + 1, $"{kind}: первый кадр с текстом подтверждает победу.");
            f.Seconds = .3;
            var winner = Pixels(Render(tv, 640, 360));
            Check(!winner.SequenceEqual(first), $"{kind}: завершилось движение итогового текста.");
            f.Phase = ScenePhase.Ready;
            f.Phase = ScenePhase.Winner;
            Check(winner.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{kind}: повтор на изменённом слое совпадает с результатом.");
            f.Results = [new("Другой результат", Group: "Команда А")];
            Check(!winner.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{kind}: замена результата меняет видимый текст.");
        }
        var selectedStyle = controller.Design(StageScene.Draw);
        var selectedNumber = selectedStyle.Layers.Single(l => l.Kind == "Number");
        f.Kind = "Names";
        f.Results = [new("Мария Соколова")];
        var styled = Pixels(Render(preview, 640, 360));
        controller.SetLayer(StageScene.Draw, selectedNumber with { Color = "#107A81", FontFamily = "Arial", Bold = !selectedNumber.Bold });
        var recolored = Pixels(Render(tv, 640, 360));
        Check(!styled.SequenceEqual(recolored) && recolored.SequenceEqual(Pixels(Render(preview, 640, 360))), "Правка стиля меняет текст на обоих экранах.");
        controller.Apply(StageScene.Draw, selectedStyle);
        Check(styled.SequenceEqual(Pixels(Render(tv, 640, 360))), "Возврат стиля точно восстанавливает кадр.");
        controller.Apply(StageScene.Draw, original);
        f.Kind = "Names";
        f.SessionSummary = true;
        f.Celebration = true;
        f.Results = Enumerable.Range(0, 8).Select(i => new SceneItem($"{names[i]} {surnames[i]}")).ToArray();
        int summaryBefore = confirmed;
        var summary = Pixels(Render(tv, 640, 360));
        Save(Render(tv, 1920, 1080), "text-summary-8");
        f.Seconds = 1.3;
        Check(confirmed == summaryBefore && summary.SequenceEqual(Pixels(Render(tv, 640, 360))), "Текстовые итоги статичны и не подтверждают тираж.");
        f.Results = f.Results.Take(7).Append(new SceneItem("Последний участник")).ToArray();
        Check(!summary.SequenceEqual(Pixels(Render(tv, 640, 360))), "На странице итогов видна восьмая строка.");
        f.SessionSummary = false;
        f.Celebration = false;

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
        Check(f.Photos.PreloadAsync([path]).GetAwaiter().GetResult().Count == 0, "Предварительная загрузка фото завершилась.");
        f.ShowPhotoNames = false;
        f.Animation = "Перебор";
        f.Candidates = [new("Мария Соколова", path)];
        f.Phase = ScenePhase.Running;
        var hidden = Pixels(Render(tv, 640, 360));
        f.Candidates = [new("Другая подпись", path)];
        Check(hidden.SequenceEqual(Pixels(Render(tv, 640, 360))), "Прокрутка фото скрывает подпись.");
        f.ShowPhotoNames = true;
        Check(!hidden.SequenceEqual(Pixels(Render(tv, 640, 360))), "Прокрутка показывает подпись по настройке.");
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
            f.ShowPhotoNames = false;
            var noCaption = Pixels(Render(tv, 640, 360));
            Save(Render(tv, 1920, 1080), "photo-no-caption");
            f.Results = [new("Другая подпись", path)];
            Check(noCaption.SequenceEqual(Pixels(Render(tv, 640, 360))), "Итоговое фото скрывает подпись.");
            f.Results = [new("Скрытое имя")];
            var missing = Pixels(Render(tv, 640, 360));
            f.Results = [new("Другое скрытое имя")];
            Check(missing.SequenceEqual(Pixels(Render(tv, 640, 360))) && !missing.SequenceEqual(noCaption), "Недоступное фото скрывает имя.");
            f.ShowPhotoNames = true;
            f.SessionSummary = true;
            f.ShowPhotoNames = false;
            Color[] colors = [Colors.Teal, Colors.Crimson, Colors.DarkOrange, Colors.MidnightBlue,
                Colors.ForestGreen, Colors.SlateBlue, Colors.Maroon, Colors.SteelBlue];
            var pictures = new List<SceneItem>();
            for (int i = 0; i < colors.Length; i++)
            {
                string file = Path.Combine(root, $"summary-photo-{i}.png");
                var tile = new DrawingVisual();
                using (var paint = tile.RenderOpen())
                {
                    paint.DrawRectangle(new SolidColorBrush(colors[i]), null, new Rect(0, 0, 160, 170));
                    paint.DrawEllipse(Brushes.AntiqueWhite, null, new Point(80, 57), 27, 27);
                    paint.DrawEllipse(Brushes.AntiqueWhite, null, new Point(80, 157), 50, 54);
                }
                var bmp = new RenderTargetBitmap(160, 170, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(tile);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using (var stream = File.Create(file)) png.Save(stream);
                pictures.Add(new(names[i], file));
            }
            f.Results = pictures;
            int callbackCount = shownA + shownB;
            bool AllPhotosVisible()
            {
                byte[] raw = Pixels(Render(panel, 320, 360));
                return Enumerable.Range(0, 2).All(screen => colors.All(color => Enumerable.Range(screen * 320 * 180, 320 * 180).Any(i =>
                    raw[i * 4] == color.B && raw[i * 4 + 1] == color.G && raw[i * 4 + 2] == color.R)));
            }
            timer.Restart();
            while (!AllPhotosVisible() && timer.Elapsed.TotalSeconds < 5)
            {
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
            Check(AllPhotosVisible() && callbackCount == shownA + shownB,
                "Все 8 фото загрузились в итогах на двух экранах без подтверждения победителя.");
            var anonymous = Pixels(Render(tv, 640, 360));
            f.Results = pictures.Select(item => item with { Label = "Другая подпись" }).ToArray();
            Check(anonymous.SequenceEqual(Pixels(Render(tv, 640, 360))), "Итоги с восемью фото скрывают все подписи.");
            Save(Render(tv, 1920, 1080), "photo-summary-8");
            f.SessionSummary = false;
            f.ShowPhotoNames = true;
            var pixels = Pixels(portrait);
            Check(Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i*4] == 128 && pixels[i*4+1] == 128 && pixels[i*4+2] == 0) > 500, "На сцене видны пиксели загруженного фото.");
        }
        finally { host.Close(); }
        CheckPhotoPreloader(controller, tv, root);
        controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, SceneTheme.Premium));
    }
}
