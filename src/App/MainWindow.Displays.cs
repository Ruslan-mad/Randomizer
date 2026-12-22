using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Randomizer.Stage;

namespace Randomizer;

public partial class MainWindow
{
    private sealed record Display(nint Handle, string Id, int Number, int X, int Y, int Width, int Height)
    {
        public override string ToString() => $"Экран {Number} · {Width}×{Height}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorData
    {
        public int Size;
        public Bounds Area, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    private delegate bool MonitorCallback(nint handle, nint device, nint rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorData info);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(System.Drawing.Point point, uint flags);

    private void CenterOnPrimary()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var primary = MonitorFromPoint(new System.Drawing.Point(0, 0), 1);
        var info = new MonitorData { Size = Marshal.SizeOf<MonitorData>(), Name = "" };
        if (handle == 0 || !GetMonitorInfo(primary, ref info)) return;
        var area = info.Work;
        var availableWidth = area.Right - area.Left;
        var availableHeight = area.Bottom - area.Top;
        // Move to the primary monitor before asking Windows for the window's effective DPI.
        if (MonitorFromWindow(handle, 2) != primary)
            SetWindowPos(handle, 0, area.Left, area.Top, availableWidth, availableHeight, 0x0014);
        var dpi = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393)
            ? GetDpiForWindow(handle) / 96d : VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (dpi <= 0) dpi = 1;
        MinWidth = Math.Min(780, availableWidth / dpi);
        MinHeight = Math.Min(460, availableHeight / dpi);
        int width = Math.Min(availableWidth, (int)Math.Round(1366 * dpi));
        int height = Math.Min(availableHeight, (int)Math.Round(768 * dpi));
        SetWindowPos(handle, 0, area.Left + (availableWidth - width) / 2,
            area.Top + (availableHeight - height) / 2, width, height, 0x0014);
    }

    private readonly DispatcherTimer screenDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private Window? stageWindow;
    private Display? output;
    private bool refreshing;
    private bool awake;
    private Display? SelectedScreen => ScreenChoice.SelectedItem as Display;
    private nint ConsoleMonitor => MonitorFromWindow(new WindowInteropHelper(this).Handle, 2);

    private static List<Display> Monitors()
    {
        var screens = new List<Display>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorData { Size = Marshal.SizeOf<MonitorData>(), Name = "" };
            if (GetMonitorInfo(handle, ref info))
            {
                var rect = info.Area;
                screens.Add(new(handle, info.Name, screens.Count + 1, rect.Left, rect.Top,
                    rect.Right - rect.Left, rect.Bottom - rect.Top));
            }
            return true;
        }, 0);
        return screens;
    }

    private void ScreensChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ScheduleScreens);
    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(ScheduleScreens);
    }
    private void PositionChanged(object? sender, EventArgs e) => ScheduleScreens();
    private void ScheduleScreens()
    {
        if (closing) return;
        screenDelay.Stop();
        screenDelay.Start();
    }

    private void RefreshScreens()
    {
        if (closing) return;
        var monitors = Monitors();
        var console = ConsoleMonitor;
        var chosen = monitors.FirstOrDefault(x => x.Id == preferences.Screen);
        var missing = preferences.Screen != null && chosen == null;
        chosen ??= monitors.FirstOrDefault(x => x.Handle != console) ?? monitors.FirstOrDefault();
        refreshing = true;
        ScreenChoice.ItemsSource = monitors;
        ScreenChoice.SelectedItem = chosen;
        refreshing = false;
        if (output != null)
        {
            var updated = monitors.FirstOrDefault(x => x.Id == output.Id && x.Handle != console);
            if (updated == null)
            {
                CloseScreen();
                Report("Экран зрителей недоступен. Показ продолжается в предпросмотре. Выберите дисплей для повторного вывода.");
            }
            else if (stageWindow != null)
            {
                output = updated;
                Position(stageWindow, updated);
            }
        }
        RenderScreenStatus();
        if (missing) ScreenStatus.Text = "Ранее выбранный дисплей не подключён. " + ScreenStatus.Text;
    }

    private void SelectScreen()
    {
        if (refreshing || SelectedScreen is not { } target) return;
        if (output != null && output.Id != target.Id) CloseScreen();
        preferences.Screen = target.Id;
        ScheduleSave();
        RenderScreenStatus();
    }

    private void RenderScreenStatus()
    {
        RefreshUpdateActions();
        var chosen = SelectedScreen;
        var open = stageWindow != null;
        DisplayName.Text = chosen == null ? "Нет дисплея" : chosen + (open ? "" : " · превью");
        Connected.Fill = open ? ColorOf("AccentBrush") : ColorOf("MutedBrush");
        ScreenButton.Content = open ? "Закрыть экран" : "Открыть экран";
        ScreenButton.IsEnabled = chosen != null && chosen.Handle != ConsoleMonitor;
        ScreenButton.Background = open ? ColorOf("AccentBrush") : Brushes.Transparent;
        ScreenButton.Foreground = ColorOf(open ? "BgBrush" : "Ink");
        ScreenButton.BorderBrush = ColorOf(open ? "AccentBrush" : "Stroke");
        RenderOutputButton(TVButton, TVPill, TVState, open, "Экран зрителей",
            open ? "Закрыть экран зрителей" : ScreenButton.IsEnabled ? "Вывести сцену на экран" : "Выбрать экран зрителей");
        ScreenStatus.Text = open ? "Сцена открыта на выбранном экране." :
            ScreenButton.IsEnabled ? "Дисплей подключён. Доступен вывод сцены." :
            "На дисплее пульта доступен предпросмотр. Для показа подключите второй экран в режиме расширения.";
        DisplayButton.ToolTip = ScreenStatus.Text;
        Displays.Children.Clear();
        foreach (Display display in ScreenChoice.Items)
        {
            var selected = chosen == display;
            var color = ColorOf(selected ? "AccentBrush" : "MutedBrush");
            var monitor = new StackPanel { Margin = new Thickness(11, 0, 11, 0), VerticalAlignment = VerticalAlignment.Bottom };
            var button = new Button
            {
                Width = selected ? 196 : 137, Height = selected ? 105 : 82, BorderThickness = new Thickness(selected ? 3 : 1),
                BorderBrush = color, Foreground = color, FontWeight = FontWeights.Bold, Content = display.Number,
                FontSize = selected ? 47 : 36, ToolTip = display.ToString()
            };
            button.Click += (_, _) => ScreenChoice.SelectedItem = display;
            monitor.Children.Add(button);
            monitor.Children.Add(new Border { Background = color, Width = 5, Height = 11 });
            monitor.Children.Add(new Border { Background = color, Width = 41, Height = 4 });
            Displays.Children.Add(monitor);
        }
    }

    private void RenderOutputButton(Button button, Border pill, TextBlock label, bool active, string name, string action)
    {
        button.Background = ColorOf(active ? "AccentBrush" : "Panel2Brush");
        button.Foreground = ColorOf(active ? "BgBrush" : "Ink");
        button.BorderBrush = ColorOf(active ? "AccentBrush" : "Stroke");
        pill.Background = ColorOf(active ? "OutputActivePill" : "Ink");
        label.Foreground = ColorOf(active ? "Ink" : "BgBrush");
        label.Text = active ? "ВКЛ" : "ВЫКЛ";
        button.ToolTip = action;
        AutomationProperties.SetName(button, $"{name} · {label.Text}");
        AutomationProperties.SetHelpText(button, action);
    }

    private void ToggleScreen(object sender, RoutedEventArgs e)
    {
        if (stageWindow != null) { CloseScreen(); return; }
        RefreshScreens();
        if (SelectedScreen is not { } screen || screen.Handle == ConsoleMonitor)
        {
            ShowPage(SettingsButton, GeneralTab);
            return;
        }
        OpenScreen(screen);
    }

    private static Window Surface() => new()
    {
        WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        Background = Brushes.Black, Topmost = true, ShowActivated = false,
        WindowStartupLocation = WindowStartupLocation.Manual, Width = 1, Height = 1
    };

    private static bool Position(Window window, Display screen, bool label = false)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        int w = label ? Math.Min(260, screen.Width) : screen.Width;
        int h = label ? Math.Min(170, screen.Height) : screen.Height;
        // SetWindowPos operates in physical pixels under PerMonitorV2, including negative origins.
        return SetWindowPos(handle, -1, screen.X + (screen.Width - w) / 2,
            screen.Y + (screen.Height - h) / 2, w, h, 0x0010);
    }

    private void OpenScreen(Display screen)
    {
        if (stageWindow != null || screen.Handle == ConsoleMonitor) return;
        bool previousIntro = Frame.ShowIntro;
        PrepareIntroOnOpen(Frame, IntroOnOpen.IsChecked == true);
        var window = Surface();
        var scene = new SceneControl(appearance);
        window.Content = scene;
        output = screen;
        stageWindow = window;
        preview.WinnerRendered -= WinnerRendered;
        scene.WinnerRendered += WinnerRendered;
        window.Closed += (_, _) =>
        {
            scene.WinnerRendered -= WinnerRendered;
            stageWindow = null;
            output = null;
            preview.WinnerRendered += WinnerRendered;
            preview.InvalidateVisual();
            UpdateOutputOptions();
            if (!closing) RenderScreenStatus();
        };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseScreen(); };
        window.MouseDown += (_, _) => Activate();
        try
        {
            Position(window, screen);
            window.Show();
            if (!Position(window, screen) || MonitorFromWindow(new WindowInteropHelper(window).Handle, 2) != screen.Handle)
                throw new InvalidOperationException("Не удалось расположить сцену на выбранном дисплее.");
            preferences.Screen = screen.Id;
            UpdateOutputOptions();
            UpdateControls();
            RenderScreenStatus();
            ScheduleSave();
        }
        catch (Exception ex)
        {
            CloseScreen();
            Frame.ShowIntro = previousIntro;
            Report($"Не удалось открыть экран. {ex.Message}");
        }
    }

    private static void PrepareIntroOnOpen(SceneFrame frame, bool introOnOpen)
    {
        if (introOnOpen) frame.ShowIntro = true;
    }

    private void CloseScreen() => stageWindow?.Close();

    private void UpdateOutputOptions()
    {
        if (stageWindow != null)
        {
            stageWindow.Cursor = HidePointer.IsChecked == true ? Cursors.None : Cursors.Arrow;
            stageWindow.ForceCursor = true;
        }
        var keepAwake = stageWindow != null && StayAwake.IsChecked == true;
        if (awake == keepAwake) return;
        if (SetThreadExecutionState(keepAwake ? 0x80000003u : 0x80000000u) != 0) awake = keepAwake;
        else Report("Windows не удалось изменить режим сна для показа.");
    }

    private async void Identify(object sender, RoutedEventArgs e)
    {
        var labels = new List<Window>();
        try
        {
            foreach (var display in Monitors())
            {
                var label = Surface();
                label.Content = new Viewbox { Margin = new Thickness(22), Child = new TextBlock
                {
                    Text = display.Number.ToString(), Foreground = ColorOf("AccentBrush"), FontWeight = FontWeights.Bold
                }};
                labels.Add(label);
                Position(label, display, true);
                label.Show();
                Position(label, display, true);
            }
            await Task.Delay(1800);
        }
        finally { foreach (var label in labels) label.Close(); }
    }
}
