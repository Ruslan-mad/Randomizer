using System.IO;
using System.Windows.Media.Imaging;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckScenes(string root)
    {
        string data = Path.Combine(root, "Appearance");
        using (var controller = new AppearanceController(data))
        {
            var preview = new SceneControl(controller);
            var tv = new SceneControl(controller);
            var frame = controller.Frame;
            frame.Celebration = false;
            frame.ShowIntro = true;
            Save(Render(tv, 1920, 1080), "19-tv-intro");
            frame.ShowIntro = false;
            frame.Phase = ScenePhase.Countdown;
            frame.Countdown = 3;
            Save(Render(tv, 1920, 1080), "20-tv-countdown");
            frame.Phase = ScenePhase.Running;
            string[] animations = ["Перебор", "Барабаны", "По разрядам", "Перекидное табло"];
            foreach (var theme in Enum.GetValues<SceneTheme>())
            {
                controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, theme));
                frame.Numbers.Clear();
                frame.Phase = ScenePhase.Running;
                var variants = new List<byte[]>();
                foreach (string animation in animations)
                {
                    frame.Animation = animation;
                    frame.Progress = .55;
                    var first = Pixels(Render(preview, 640, 360));
                    var second = Pixels(Render(tv, 640, 360));
                    if (!first.SequenceEqual(second))
                        throw new InvalidOperationException($"Разные кадры ТВ и предпросмотра: {theme}, {animation}");
                    if (variants.Any(previous => first.SequenceEqual(previous)))
                        throw new InvalidOperationException($"Совпадают разные анимации: {theme}, {animation}");
                    variants.Add(first);
                    if (theme == SceneTheme.Premium && animation is "Барабаны" or "Перекидное табло")
                        Save(Render(tv, 1920, 1080), animation == "Барабаны" ? "21-tv-reels" : "22-tv-flip");
                }
                Check(variants.Count == 4, $"{theme} — четыре разных анимации, кадры ТВ и предпросмотра совпадают.");
                frame.Phase = ScenePhase.Winner;
                frame.Numbers.Add(42);
                Save(Render(tv, 1920, 1080), "tv-" + theme);
            }
            controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, SceneTheme.Premium));
            frame.Celebration = true;
            Save(Render(tv, 1920, 1080), "23-tv-celebration");
            frame.Numbers.Add(83);
            frame.Numbers.Add(97);
            frame.Count = 3;
            Save(Render(tv, 1920, 1080), "24-tv-multiple");
            Save(Render(tv, 768, 1366), "tv-portrait");
            frame.Celebration = false;
            frame.Count = 100;
            frame.Digits = 9;
            frame.GridLayout = true;
            frame.Numbers.Clear();
            for (int i = 0; i < 100; i++) frame.Numbers.Add(999999900 + i);
            var hundred = Render(tv, 1920, 1080);
            Save(hundred, "tv-100");
            frame.Numbers[^1] = 123456789;
            Check(!Pixels(hundred).SequenceEqual(Pixels(Render(tv, 1920, 1080))), "На ТВ виден и сотый девятизначный номер.");
            frame.Blackout = true;
            var black = Pixels(Render(tv, 640, 360));
            Check(black.Where((_, i) => i % 4 != 3).All(c => c == 0), "Чёрная маска закрывает всю сцену.");
            frame.Blackout = false;

            var before = controller.Design(StageScene.Draw);
            var title = controller.GetLayers(StageScene.Intro).First(layer => layer.Kind == "Text");
            controller.SetLayer(StageScene.Intro, title with { Text = "Фестиваль", X = 920 });
            Check(controller.Design(StageScene.Draw) == before, "Редактирование заставки не меняет розыгрыш.");
            Check(controller.Undo(StageScene.Intro) && controller.GetLayers(StageScene.Intro).Contains(title),
                "Отмена возвращает слой.");
            Check(controller.Undo(StageScene.Intro, true), "Повтор правки.");
            controller.SaveTemplate(StageScene.Intro, "Фестиваль");
            Check(controller.Flush(), "Оформление сохранено.");
        }
        using var restored = new AppearanceController(data);
        Check(restored.Templates.Single().Name == "Фестиваль" &&
            restored.GetLayers(StageScene.Intro).Any(l => l.Text == "Фестиваль" && l.X == 920) &&
            restored.GetStyle(StageScene.Draw).Theme == SceneTheme.Premium, "Сцены и шаблон восстановлены из Data.");
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }
}
