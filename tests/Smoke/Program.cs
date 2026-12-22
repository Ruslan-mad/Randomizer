using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Randomizer;
using Randomizer.Core;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static MainWindow window = null!;
    private static string screens = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
        screens = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("artifacts", "screens"));
        Directory.CreateDirectory(screens);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Randomizer;component/Controls.xaml", UriKind.Relative)
        });
        var root = Directory.CreateTempSubdirectory("Randomizer-Smoke-");
        try
        {
            if (args is [_, "--editor-themes-only"])
            {
                CheckEditorThemes(root.FullName);
                return 0;
            }
            if (args is [_, "--project-integration-only"])
            {
                CheckProjectIntegration(root.FullName);
                return 0;
            }
            if (args is [_, var projectVideo, "--project-video-only"])
            {
                CheckProjectVideo(root.FullName, Path.GetFullPath(projectVideo));
                return 0;
            }
            if (args is [_, "--theme-model-only"])
            {
                CheckThemeModel(root.FullName);
                CheckBackdropPosition(root.FullName);
                CheckLegacyLayerIds(root.FullName);
                return 0;
            }

            if (args is [_, "--neon-halo-only"])
            {
                CheckNeonHalo();
                return 0;
            }
            if (args is [_, "--output-buttons-only"])
            {
                CheckOutputButtons(root.FullName, capture: true);
                return 0;
            }
            CheckSceneInvalidation(root.FullName);
            if (args is [_, var video, "--perf-only"])
            {
                CheckVideo(root.FullName, Path.GetFullPath(video));
                return 0;
            }
            string data = Path.Combine(root.FullName, "Data");
            CheckOutputButtons(root.FullName, capture: false);
            CheckLegacyWeightedSettings(Path.Combine(root.FullName, "LegacyWeighted"));
            Open(data);
            var expected = CheckConsole(args.Length > 1 ? args[1] : null);
            CheckKeyboard();
            CheckModeConsole();
            window.Close();
            Pump(100);
            using (var store = new SqliteResultStore(data))
            {
                var history = store.AllHistory();
                Check(history.Count == 1 && history[0].Revealed && history[0].Numbers.SequenceEqual(expected),
                    "В реальной истории сохранён только один боевой тираж.");
            }
            var photoCheck = CheckPhotoRestart(Path.Combine(root.FullName, "PhotoData"));
            Until(() => photoCheck.IsCompleted, "Проверка фото завершилась.", 15000);
            photoCheck.GetAwaiter().GetResult();
            CheckIntroOnOpen(root.FullName);
            var relocated = Path.Combine(root.FullName, "Проверка переноса", "Data");
            CopyData(data, relocated);
            Open(relocated);
            Check(Frame.Numbers.SequenceEqual(expected) && Frame.Phase == ScenePhase.Winner,
                "Перезапуск пульта на копии Data восстановил тот же результат.");
            Check(Field<ComboBox>("AnimationBox").SelectedItem as string == "Волна", "После перезапуска восстановлен эффект текста.");
            Check(Field<Slider>("TextSpeedSlider").Value == 9 && Field<DockPanel>("TextSpeedOptions").IsVisible,
                "Скорость текста восстановлена после перезапуска и видна в текстовом режиме.");
            Field<ComboBox>("KindBox").SelectedIndex = 1;
            Check(Field<ComboBox>("AnimationBox").SelectedItem as string == "Перебор" && !Field<DockPanel>("TextSpeedOptions").IsVisible,
                "Числовой эффект сохранён отдельно от текстового; ползунок скрыт для чисел.");
            Field<ComboBox>("KindBox").SelectedIndex = 2;
            Check(Field<ComboBox>("AnimationBox").SelectedItem as string == "Волна", "Текстовый эффект восстановлен после обратного переключения.");
            Check(Field<NumberField>("CountBox").Value == 3, "Настройки тиража сохранены.");
            Field<ComboBox>("KindBox").SelectedIndex = 5;
            var restoredTeamFields = Descendants<TextBox>(Field<StackPanel>("TeamNamesPanel")).ToArray();
            Check(restoredTeamFields[0].Text == "Оранжевые" && restoredTeamFields[1].Text == "Фиолетовые",
                "Названия команд восстановлены после перезапуска.");
            Field<ComboBox>("KindBox").SelectedIndex = 2;
            Check(Field<CheckBox>("SoundBox").IsChecked == false, "На новом пути сохранено отключение звука.");
            window.Close();
            Pump(100);
            CheckRecovery(Path.Combine(root.FullName, "Recovery"));
            CheckSessionSummary(root.FullName);
            CheckAudio(root.FullName);
            CheckScenes(root.FullName);
            CheckThemeModel(root.FullName);
            CheckBackdropPosition(root.FullName);
            CheckProjectIntegration(root.FullName);
            CheckNeonHalo();
            if (args.Length > 1) CheckVideo(root.FullName, Path.GetFullPath(args[1]));
            Console.WriteLine($"PASS  {screens}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            if (window?.IsVisible == true)
            {
                Capture("failure");
                Console.Error.WriteLine(Field<TextBlock>("NoticeText").Text);
                Console.Error.WriteLine(Field<TextBlock>("Problem").Text);
                window.Close();
            }
            return 1;
        }
        finally
        {
            app.Shutdown();
            if (root.Name.StartsWith("Randomizer-Smoke-", StringComparison.Ordinal))
                root.Delete(recursive: true);
        }
    }

    private static void CopyData(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
    }

    private static void Open(string data)
    {
        var clock = Stopwatch.StartNew();
        window = new MainWindow(data)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowState = WindowState.Normal,
            Left = -16000,
            Top = -16000,
            Width = 1366,
            Height = 768
        };
        window.ContentRendered += (_, _) =>
        {
            if (!clock.IsRunning) return;
            clock.Stop();
            Console.WriteLine($"TIME  От конструктора пульта до ContentRendered {clock.ElapsedMilliseconds} мс.");
        };
        window.Show();
        Pump(120);
    }

    private static SceneControl Preview => (SceneControl)Field<ContentControl>("PreviewHost").Content;
    private static SceneFrame Frame => Preview.Controller.Frame;

    private static T Field<T>(string name) where T : FrameworkElement =>
        window.FindName(name) as T ?? throw new InvalidOperationException($"Не найден элемент {name}.");

    private static void Click(string name) => Click(Field<ButtonBase>(name));

    private static void Click(ButtonBase button)
    {
        if (!button.IsEnabled || !button.IsVisible)
            throw new InvalidOperationException($"Недоступная кнопка {button.Name}.");
        if (button is CheckBox toggle) toggle.IsChecked = toggle.IsChecked != true;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        Pump(25);
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Until(Func<bool> done, string operation, int timeout = 6000)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.ElapsedMilliseconds < timeout) Pump(40);
        Check(done(), operation);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Проверка не прошла. " + message);
        Console.WriteLine("OK    " + message);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T result) yield return result;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Capture(string name)
    {
        window.UpdateLayout();
        var content = window;
        Save(Render(content, (int)Math.Round(content.ActualWidth), (int)Math.Round(content.ActualHeight)), name);
    }

    private static RenderTargetBitmap Render(FrameworkElement element, int width, int height)
    {
        if (element is not Window && VisualTreeHelper.GetParent(element) == null)
        {
            element.InvalidateVisual();
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
        }
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        return bitmap;
    }

    private static void Save(BitmapSource bitmap, string name)
    {
        using var output = File.Create(Path.Combine(screens, name + ".png"));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(output);
    }
}
