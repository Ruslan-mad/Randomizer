using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckBackdropPosition(string root)
    {
        string path = Path.Combine(root, "BackdropPosition");
        using var controller = new AppearanceController(path);
        string file = Path.Combine(root, "position-16x9.png");
        byte[] green = new byte[16 * 9 * 4];
        for (int i = 0; i < green.Length; i += 4) { green[i + 1] = 255; green[i + 3] = 255; }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 9, 96, 96, PixelFormats.Bgra32, null, green, 64)));
        using (var output = File.Create(file)) png.Save(output);
        string relative = Wait(controller.ImportAsync(file));
        controller.SetStyle(controller.SharedStyle with { Background = Backdrop.Image, File = relative });
        var preview = new SceneControl(controller) { Editing = StageScene.Intro };
        var live = new SceneControl(controller);
        var editor = new AppearanceEditorControl(controller);
        var host = Host(editor, 1200, 700);
        try
        {
            Pump(75);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var begin = typeof(AppearanceEditorControl).GetMethod("BeginDrag", flags)!;
            var move = typeof(AppearanceEditorControl).GetMethod("MoveDragTo", flags)!;
            var end = typeof(AppearanceEditorControl).GetMethod("EndDrag", flags)!;
            void SelectBackdrop() => Click(Descendants<Button>(editor).Single(b =>
                b.Content is string title && title.EndsWith("Общий фон", StringComparison.Ordinal)));
            bool Start(Point point) => (bool)begin.Invoke(editor, [point])!;
            void Move(Point point) => move.Invoke(editor, [point]);
            void Stop() => end.Invoke(editor, null);

            var start = new Point(50, 50);
            Check(Start(start), "Первое нажатие по пустому полю сразу позволяет перетащить фон.");
            Stop();
            Check(controller.Undo(StageScene.Draw) && controller.SharedStyle.Background == Backdrop.Theme &&
                  controller.Undo(StageScene.Draw, true) && controller.SharedStyle.Background == Backdrop.Image,
                "Нажатие без движения выбирает фон без записи пустого шага отмены.");
            Check(Start(start), "Фон перетаскивается со свободного участка.");
            Move(new Point(120, 110));
            Move(new Point(250, 200));
            Stop();
            var shifted = controller.SharedStyle;
            Check(shifted.OffsetX == 200 && shifted.OffsetY == 150 &&
                Enum.GetValues<StageScene>().All(scene => controller.GetStyle(scene) == shifted),
                "Перетаскивание смещает общий фон в координатах холста.");
            Check(controller.Undo(StageScene.Draw) && controller.SharedStyle.OffsetX == 0 &&
                  controller.Undo(StageScene.Draw, true) && controller.SharedStyle == shifted,
                "Весь жест отменяется и повторяется одним шагом.");
            foreach (bool cover in new[] { true, false })
                Check(StageArt.MediaBounds(1920, 1080, shifted with { Cover = cover }) == new Rect(200, 150, 1920, 1080),
                    "Даже фон 16:9 смещается после заполнения или вписывания.");
            Check(BackgroundPixel(Render(live, 320, 180), 8, 8) == 0 &&
                  BackgroundPixel(Render(preview, 320, 180), 8, 8) == 0 &&
                  BackgroundPixel(Render(live, 320, 180), 38, 29) == 255 &&
                  BackgroundPixel(Render(preview, 320, 180), 38, 29) == 255,
                "Фон и открывшаяся подложка одинаковы в эфире и предпросмотре.");

            var heading = controller.GetLayers(StageScene.Draw)[0];
            SelectBackdrop();
            Check(Start(new Point(heading.X, heading.Y)), "Слой поверх фона получает щелчок первым.");
            Move(new Point(heading.X + 80, heading.Y + 40));
            Stop();
            Check(controller.SharedStyle == shifted && controller.GetLayers(StageScene.Draw)[0] != heading,
                "Перетаскивание верхнего слоя сохраняет положение фона.");

            foreach (var unavailable in new[] { shifted with { Locked = true }, shifted with { Visible = false } })
            {
                controller.SetStyle(unavailable);
                SelectBackdrop();
                Check(!Start(start) && controller.SharedStyle == unavailable, "Заблокированный или скрытый фон не перетаскивается.");
            }
            controller.SetStyle(shifted);
            SelectBackdrop();
            Click(Descendants<Button>(editor).Single(b => Equals(b.Content, "По центру")));
            Check(controller.SharedStyle.OffsetX == 0 && controller.SharedStyle.OffsetY == 0, "Кнопка «По центру» сбрасывает смещение.");
            controller.SetStyle(shifted with { OffsetX = 9000, OffsetY = -9000 });
            Check(controller.SharedStyle.OffsetX == 864 && controller.SharedStyle.OffsetY == -486,
                "Смещение ограничено внутри рабочей области.");
            controller.SetStyle(shifted);
            Check(controller.SaveThemeAs("Сдвиг") && controller.Flush(), "Смещение сохраняется в теме и проекте.");
            using var restored = new AppearanceController(path);
            Check(restored.SharedStyle == shifted && restored.Themes.Single().Design.Style == shifted,
                "Повторное открытие восстанавливает смещение общего фона.");
        }
        finally { host.Close(); }
    }

    private static byte BackgroundPixel(BitmapSource bitmap, int x, int y)
    {
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[1];
    }
}
