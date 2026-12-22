using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Randomizer.Core;
using Randomizer.Stage;

namespace Randomizer;

public partial class MainWindow : Window
{
    private readonly List<TextBox> teamNameBoxes = [];
    private readonly string[] teamNameValues = Enumerable.Repeat(string.Empty, 10).ToArray();
    private bool rebuildingTeamNames;
    private readonly string dataPath;
    private readonly string preferencesPath;
    private Preferences preferences;
    private readonly SqliteResultStore store;
    private readonly DrawEngine engine;
    private readonly AppearanceController appearance;
    private readonly SoundController sound;
    private readonly SceneControl preview;
    private SceneFrame Frame => appearance.Frame;
    private bool closing;
    private bool loading;
    private bool syncingSound;

    internal static MainWindow ForProject(EventPackageSession session, string machinePath, string workingPath, bool startup)
    {
        var window = new MainWindow(session.DataPath, session, machinePath);
        window.projectStartup = startup;
        window.workingPath = workingPath;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        if (startup)
        {
            window.SourceInitialized += (_, _) => window.CenterOnPrimary();
            window.Loaded += (_, _) => window.CenterOnPrimary();
            window.ContentRendered += (_, _) => window.CheckAtLaunch();
        }
        return window;
    }

    public MainWindow(string dataPath) : this(dataPath, null, null) { }

    private MainWindow(string dataPath, EventPackageSession? session, string? machinePath)
    {
        projectSession = session;
        this.machinePath = machinePath;
        InitializeComponent();
        this.dataPath = Path.GetFullPath(dataPath);
        DataLocation.Text = this.dataPath;
        preferencesPath = Path.Combine(this.dataPath, "settings.json");
        store = new SqliteResultStore(this.dataPath,
            message => Dialog.Show(null, "Восстановление истории", message, "Восстановить"));
        try
        {
            preferences = Preferences.Load(preferencesPath);
            if (machinePath != null)
            {
                try { DisplayPreferences.Read(Path.Combine(machinePath, "display.json")).Apply(preferences); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    Report($"Не удалось прочитать параметры экрана этого компьютера. {ex.Message}");
                }
            }
            engine = new DrawEngine(store);
            appearance = new AppearanceController(this.dataPath, libraryPath: machinePath == null ? null : Path.Combine(machinePath, "Themes"));
            if (appearance.RecoveryAvailable && Dialog.Show(null, "Восстановление оформления",
                "Не удалось прочитать оформление. Восстановить резервную копию? Исходный файл будет сохранён.", "Восстановить"))
                appearance.RestoreBackup();
            preview = new SceneControl(appearance);
            preview.WinnerRendered += WinnerRendered;
            PreviewHost.Content = preview;
            sound = new SoundController(this.dataPath, Report, message => Dialog.Show(null, "Восстановление звука", message, "Восстановить"));
            Frame.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(SceneFrame.SessionSummary) or nameof(SceneFrame.Blackout))
                    RefreshSummaryControls();
                if (e.PropertyName == nameof(SceneFrame.ShowPhotoNames) && ShowingSummary)
                    RecalculateSummaryLayout(summaryPage);
                if (e.PropertyName == nameof(SceneFrame.ShowIntro)) RenderIntroButton();
            };
            RenderIntroButton();
            InitControls();
            ApplyPreferences();
            ShowPage(DrawTab);
            RestoreOnLaunch();
            RefreshRecent();
            if (store.BackupWarning != null) Report(store.BackupWarning);
            if (appearance.Error != null) Report(appearance.Error);

            SizeChanged += (_, _) => ResizeLayout();
            StateChanged += (_, _) =>
            {
                ResizeLayout();
                if (WindowState != WindowState.Minimized) preview.InvalidateVisual();
            };
            Loaded += OnLoaded;
            PreviewKeyDown += HotKey;
            PreviewMouseDown += (_, e) =>
            {
                if (e.OriginalSource is Border or Grid or SceneControl) Shell.Focus();
            };
            Activated += (_, _) =>
            {
                if (IsLoaded && CanEdit && Problem.Visibility == Visibility.Visible) UpdateControls();
            };
            // Mouse commands return transport control to the console. Keyboard navigation keeps its focus.
            foreach (var button in new[] { TVButton, IntroButton, BlackButton })
            {
                button.PreviewMouseLeftButtonUp += (_, _) =>
                    Dispatcher.BeginInvoke(() => { if (!closing && DrawPage.IsVisible) Shell.Focus(); });
            }
            Closing += Shutdown;
            if (session != null) InitProject();
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ResizeLayout();
        Shell.Focus();
        SystemEvents.DisplaySettingsChanged += ScreensChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        LocationChanged += PositionChanged;
        RefreshScreens();
        if (KindBox.SelectedIndex != 3)
        {
            LoadSavedPhotoEntries();
            _ = PreloadPhotoEntriesAsync();
        }
        if ((projectSession == null || projectStartup) && preferences.AutoOpen &&
            SelectedScreen is { } display && display.Handle != ConsoleMonitor &&
            (preferences.Screen == null || display.Id == preferences.Screen))
            OpenScreen(display);
        SavePreferences();
        projectTracking = projectSession != null;
    }

    private void ResizeLayout()
    {
        ChromeFrame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        var width = ActualWidth - ChromeFrame.Margin.Left * 2 - 2;
        var height = ActualHeight - ChromeFrame.Margin.Top * 2 - 2;
        Scale.ScaleX = Scale.ScaleY = Math.Clamp(Math.Min(width / 1364, height / 766), .54, 1.65);
    }

    private Brush ColorOf(string name) => (Brush)FindResource(name);
    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void InitControls()
    {
        AnimationBox.ItemsSource = DrawAnimations.Numeric;
        KindBox.ItemsSource = new[] { "Случайное число", "Несколько чисел", "Имена", "Фотографии", "Билеты", "Команды", "Призы" };
        KindBox.SelectedIndex = 0;
        TeamCountBox.Text = "2";
        ModeBox.ItemsSource = new[] { "По времени", "Вручную" };
        LayoutBox.ItemsSource = new[] { "В ряд", "Сетка" };
        Period.ItemsSource = new[] { "Все даты", "Сегодня", "Вчера", "Указать дату" };
        Period.SelectedIndex = 0;
        DateFilter.Text = DateTime.Today.ToString("dd.MM.yyyy");
        Period.SelectionChanged += (_, _) => FilterHistory();
        DateFilter.TextChanged += (_, _) => FilterHistory();
        Search.TextChanged += (_, _) => FilterHistory();
        ScreenChoice.SelectionChanged += (_, _) => SelectScreen();

        foreach (var box in new[] { FromBox, ToBox, CountBox, DurationBox, CountdownBox, Nudge })
            box.Changed += OptionsChanged;
        foreach (var combo in new[] { ModeBox, AnimationBox, LayoutBox })
            combo.SelectionChanged += (_, _) => OptionsChanged();
        foreach (var check in new[] { NoRepeatsBox, UseCountdown, RestoreLast, OpenOnLaunch, IntroOnOpen,
            HidePointer, StayAwake, Celebrate, ManualOverride, ShowPhotoNamesBox })
        {
            check.Checked += (_, _) => OptionsChanged();
            check.Unchecked += (_, _) => OptionsChanged();
        }
        ManualInput.TextChanged += (_, _) => UpdateControls();
        EntriesInput.TextChanged += (_, _) => { if (!loading) { UpdateControls(); ScheduleSave(); } };
        ParticipantInput.TextChanged += (_, _) => { if (!loading) { UpdateControls(); ScheduleSave(); } };
        TeamCountBox.Changed += TeamCountChanged;
        TextSpeedSlider.ValueChanged += (_, _) =>
        {
            TextSpeedValue.Text = $"{(int)Math.Round(TextSpeedSlider.Value)}/с";
            OptionsChanged();
        };
        sound.Changed += SyncSound;
        SoundBox.Click += (_, _) => sound.Enabled = SoundBox.IsChecked == true;
        VolumeSlider.ValueChanged += (_, _) => { if (!syncingSound) sound.Volume = (int)VolumeSlider.Value; };
        SyncSound();
        appearance.Changed += (_, _) =>
        {
            if (ShowingSummary) RecalculateSummaryLayout(summaryPage);
            if (appearance.Error is { } error) Report(error);
        };
        pulse.Tick += (_, _) => Tick();
        saveDelay.Tick += (_, _) => SavePreferences();
        screenDelay.Tick += (_, _) => { screenDelay.Stop(); RefreshScreens(); };
        InitKeys();
        InitUpdates();
    }

    private void SyncSound()
    {
        syncingSound = true;
        SoundBox.IsChecked = sound.Enabled;
        VolumeSlider.Value = sound.Volume;
        VolumeSlider.IsEnabled = sound.Enabled;
        VolumeSlider.ToolTip = $"Громкость {sound.Volume}%";
        Speaker.Content = sound.Enabled && sound.Volume > 0 ? "\uE767" : "\uE74F";
        syncingSound = false;
    }

    private void Mute(object sender, RoutedEventArgs e) => sound.Enabled = !sound.Enabled;
    private void SwitchPage(object sender, RoutedEventArgs e) => ShowPage((Button)sender);
    private void BackToDraw(object sender, RoutedEventArgs e) => ShowPage(DrawTab);
    private void DisplaySettings(object sender, RoutedEventArgs e) => ShowPage(SettingsButton, GeneralTab);
    private void SoundSettings(object sender, RoutedEventArgs e) => ShowPage(SettingsButton, SoundTab);
    private void ChooseSection(object sender, RoutedEventArgs e) => ShowPage(SettingsButton, (Button)sender);

    private void ShowPage(Button tab, Button? section = null)
    {
        CancelAssignment();
        if (section != SoundTab) sound.StopPreview();
        foreach (var item in new[] { DrawTab, EditorTab, HistoryTab })
        {
            item.BorderBrush = item == tab ? ColorOf("AccentBrush") : Brushes.Transparent;
            item.Foreground = item == tab ? Brushes.White : ColorOf("MutedBrush");
            item.FontWeight = item == tab ? FontWeights.SemiBold : FontWeights.Normal;
        }
        SettingsButton.Foreground = tab == SettingsButton ? ColorOf("AccentBrush") : Brushes.White;
        DrawPage.Visibility = VisibleIf(tab == DrawTab);
        EditorPage.Visibility = VisibleIf(tab == EditorTab);
        HistoryPage.Visibility = VisibleIf(tab == HistoryTab);
        SettingsPage.Visibility = VisibleIf(tab == SettingsButton);
        if (tab == EditorTab) EditorPage.Content ??= new AppearanceEditorControl(appearance);
        if (tab == HistoryTab) { CloseDetails(); LoadHistory(); }
        if (tab == SettingsButton)
        {
            foreach (var button in new[] { GeneralTab, KeysTab, DataTab, SoundTab, UpdatesTab })
            {
                button.Background = button == section ? ColorOf("AccentBrush") : Brushes.Transparent;
                button.Foreground = button == section ? ColorOf("BgBrush") : Brushes.White;
            }
            GeneralSection.Visibility = VisibleIf(section == GeneralTab);
            SoundSection.Visibility = VisibleIf(section == SoundTab);
            KeysSection.Visibility = VisibleIf(section == KeysTab);
            DataSection.Visibility = VisibleIf(section == DataTab);
            UpdatesSection.Visibility = VisibleIf(section == UpdatesTab);
            if (section == SoundTab) SoundSection.Content ??= sound.CreateSettings(this);
            if (section == GeneralTab && IsLoaded) RefreshScreens();
        }
        if (tab == DrawTab) preview.InvalidateVisual();
        ShowAwayStatus();
        RefreshUpdateActions();
        Shell.Focus();
    }

    private void ZoomPreview(object sender, RoutedEventArgs e)
    {
        var expand = LeftPanel.Visibility == Visibility.Visible;
        LeftPanel.Visibility = VisibleIf(!expand);
        Grid.SetColumn(LiveArea, expand ? 0 : 1);
        Grid.SetColumnSpan(LiveArea, expand ? 2 : 1);
        FullPreview.Content = expand ? "\uE73F" : "\uE740";
        FullPreview.ToolTip = expand ? "Вернуть панель настроек" : "Развернуть предпросмотр";
    }

    private void ToggleNumbers(object sender, RoutedEventArgs e)
    {
        var show = NumberOptions.Visibility != Visibility.Visible;
        NumberOptions.Visibility = VisibleIf(show);
        CollapseNumbers.Content = show ? "\uE70D" : "\uE70E";
    }

    private void Report(string message)
    {
        NoticeText.Text = message;
        Notice.Visibility = Visibility.Visible;
    }

    private void Dismiss(object sender, RoutedEventArgs e)
    {
        Notice.Visibility = Visibility.Collapsed;
        UpdateControls();
    }
    private void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) Maximize(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Quit(object sender, RoutedEventArgs e) => Close();

    private void Shutdown(object? sender, CancelEventArgs e)
    {
        if (installing && !restartApproved) { e.Cancel = true; return; }
        if (DeferProjectClose())
        {
            e.Cancel = true;
            return;
        }
        if (state == Live.SaveFailed && !Dialog.Show(this, "Запись не завершена",
            "Если закрыть программу, несохранённый результат может быть потерян. Закрыть пульт?", "Закрыть"))
        {
            e.Cancel = true;
            return;
        }
        closing = true;
        updateRequest?.Cancel();
        updateClient.Dispose();
        ForgetRelease();
        SystemEvents.DisplaySettingsChanged -= ScreensChanged;
        SystemEvents.PowerModeChanged -= PowerChanged;
        LocationChanged -= PositionChanged;
        pulse.Stop();
        CancelPhotoLoading();
        screenDelay.Stop();
        CloseScreen();
        sound.Dispose();
        if (projectSession == null && saveDelay.IsEnabled && !SavePreferences())
            Dialog.Show(this, "Настройки не сохранены", "Проверьте доступ к папке Data и свободное место.");
        if (engine.Snapshot.Phase == DrawPhase.Running)
        {
            try { engine.Cancel(); }
            catch (Exception ex) { Dialog.Show(this, "Тираж прерван без выбора", ex.Message); }
        }
        appearance.Dispose();
        store.Dispose();
    }
}
