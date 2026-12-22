using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Randomizer.Core;

namespace Randomizer;

public partial class App : Application
{
    private static string MachinePath => Path.Combine(AppContext.BaseDirectory, "Data");
    private static string WorkingPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Randomizer", "Working");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        if (e.Args is [PortableUpdate.Switch])
        {
            try { await PortableUpdate.ApplyAsync(); Shutdown(); }
            catch (Exception ex)
            {
                Dialog.Show(null, "Обновление не завершено", ex.Message);
                Shutdown(1);
            }
            return;
        }
        try
        {
            Directory.CreateDirectory(MachinePath);
            var session = await EventPackageSession.CreateAsync(WorkingPath);
            try
            {
                MainWindow = Randomizer.MainWindow.ForProject(session, MachinePath, WorkingPath, startup: true);
                MainWindow.ContentRendered += (_, _) => PortableUpdate.NotifyReady();
                MainWindow.Show();
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }
        }
        catch (Exception ex)
        {
            Dialog.Show(null, "Не удалось открыть пульт",
                $"Не удалось создать временный проект.\n\n{ex.Message}");
            Shutdown(1);
        }
    }
}

internal static class Dialog
{
    public static bool Show(Window? owner, string title, string message, string? confirm = null) =>
        ShowCore(owner, title, message, confirm, null) == 1;

    public static int Choose(Window? owner, string title, string message, string confirm, string alternate) =>
        ShowCore(owner, title, message, confirm, alternate);

    private static int ShowCore(Window? owner, string title, string message, string? confirm, string? alternate)
    {
        var box = new Window
        {
            Title = title, ShowInTaskbar = owner == null, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, Width = Math.Min(540, SystemParameters.WorkArea.Width - 12),
            MaxHeight = SystemParameters.WorkArea.Height * .85, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner?.IsVisible == true ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Background = (Brush)Application.Current.FindResource("PanelBrush"), Foreground = Brushes.White,
            FontSize = 17
        };
        if (owner?.IsVisible == true) box.Owner = owner;
        var panel = new DockPanel();
        var header = new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        if (confirm != null)
            buttons.Children.Add(new Button { IsCancel = true, Content = "Отмена", Margin = new Thickness(0,0,10,0) });
        int decision = 0;
        if (alternate != null)
        {
            var skip = new Button { Content = alternate, Margin = new Thickness(0, 0, 10, 0) };
            skip.Click += (_, _) => { decision = 2; box.DialogResult = true; };
            buttons.Children.Add(skip);
        }
        var ok = new Button { Content = confirm ?? "Закрыть", Style = (Style)box.FindResource("Action"), IsCancel = confirm == null };
        ok.Click += (_, _) => { decision = 1; box.DialogResult = true; };
        buttons.Children.Add(ok);
        panel.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 17, 0, 22),
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
        });
        box.Content = new Border
        {
            BorderBrush = (Brush)box.FindResource("Stroke"), BorderThickness = new Thickness(1),
            Padding = new Thickness(24), Child = panel
        };
        return box.ShowDialog() == true ? Math.Max(1, decision) : 0;
    }
}
