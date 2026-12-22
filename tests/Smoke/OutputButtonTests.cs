using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randomizer;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckOutputButtons(string root, bool capture)
    {
        Open(Path.Combine(root, "OutputButtons"));
        var stage = typeof(MainWindow).GetField("stageWindow", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var renderScreen = typeof(MainWindow).GetMethod("RenderScreenStatus", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var intro = Field<Button>("IntroButton");
        var tv = Field<Button>("TVButton");
        var settings = Field<Button>("ScreenButton");
        try
        {
            CheckState(intro, "IntroState", false, "Заставка", "Показать заставку");
            CheckState(tv, "TVState", false, "Экран зрителей");
            Check(Equals(settings.Content, "Открыть экран"), "Настройки предлагают открыть выключенный экран.");
            CaptureRow("01-output-off");

            Hotkey(Key.F5);
            Check(Frame.ShowIntro, "F5 включает заставку.");
            CheckState(intro, "IntroState", true, "Заставка", "Скрыть заставку");
            CaptureRow("02-intro-on");
            Click("IntroButton");
            CheckState(intro, "IntroState", false, "Заставка");

            // Inject an unshown output window so the actual console can render both states
            // without moving a window to a physical audience display.
            var outputWindow = new Window { ShowActivated = false, ShowInTaskbar = false };
            outputWindow.Closed += (_, _) =>
            {
                stage.SetValue(window, null);
                renderScreen.Invoke(window, null);
            };
            stage.SetValue(window, outputWindow);
            PrepareIntro(Frame, enabled: true);
            renderScreen.Invoke(window, null);
            CheckState(intro, "IntroState", true, "Заставка");
            CheckState(tv, "TVState", true, "Экран зрителей", "Закрыть экран зрителей");
            Check(Equals(settings.Content, "Закрыть экран") && BrushColor(settings.Background) == Color.FromRgb(56, 243, 177),
                "В настройках открытый экран выделен бирюзовым и предлагает закрытие.");
            CaptureRow("03-both-on");
            if (capture) Capture("03-console-both-on");

            Hotkey(Key.F5);
            CheckState(intro, "IntroState", false, "Заставка");
            CaptureRow("04-screen-on");
            Hotkey(Key.F11);
            Check(stage.GetValue(window) == null, "F11 закрывает тестовый экран зрителей.");
            CheckState(tv, "TVState", false, "Экран зрителей");
            Check(Equals(settings.Content, "Открыть экран"), "После закрытия настройки снова предлагают открыть экран.");

            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var start = Field<Button>("StartButton");
            var startLabel = Field<TextBlock>("ActionLabel");
            var startBounds = startLabel.TransformToAncestor(start).TransformBounds(new Rect(startLabel.RenderSize));
            Check(tv.ActualWidth == intro.ActualWidth && startBounds.Width >= startLabel.ActualWidth - 1 &&
                startBounds.Right <= start.ActualWidth, "При минимальном размере кнопки симметричны, надпись «Старт» полностью помещается.");
            CaptureRow("05-output-min-size");
        }
        finally
        {
            window.Close();
            Pump(80);
        }

        void CheckState(Button button, string stateName, bool active, string name, string? action = null)
        {
            string expected = active ? "ВКЛ" : "ВЫКЛ";
            var background = active ? Color.FromRgb(56, 243, 177) : Color.FromRgb(43, 48, 51);
            Check(Field<TextBlock>(stateName).Text == expected && BrushColor(button.Background) == background &&
                AutomationProperties.GetName(button) == $"{name} · {expected}" &&
                (action == null || Equals(button.ToolTip, action) && AutomationProperties.GetHelpText(button) == action),
                $"{name} показывает {expected}, нужную заливку и доступное состояние.");
        }

        void Hotkey(Key key)
        {
            var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            Field<Grid>("Shell").RaiseEvent(input);
            Pump(25);
        }

        void CaptureRow(string name)
        {
            if (!capture) return;
            window.UpdateLayout();
            var bitmap = Render(window, (int)Math.Round(window.ActualWidth), (int)Math.Round(window.ActualHeight));
            var row = Field<Grid>("TransportRow");
            var bounds = row.TransformToAncestor(window).TransformBounds(new Rect(row.RenderSize));
            bounds.Inflate(8, 8);
            var crop = new Int32Rect((int)Math.Floor(bounds.X), (int)Math.Floor(bounds.Y),
                (int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height));
            Save(new CroppedBitmap(bitmap, crop), name);
        }

        static Color BrushColor(Brush brush) => ((SolidColorBrush)brush).Color;
    }
}
