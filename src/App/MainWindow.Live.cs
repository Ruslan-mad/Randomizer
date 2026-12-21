using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Randomizer.Core;
using Randomizer.Stage;

namespace Randomizer;

public partial class MainWindow
{
    private enum Live { Ready, Countdown, Running, SaveFailed, Revealing, Pending, MarkFailed, Winner, Replay }
    private Live state;
    private readonly DispatcherTimer pulse = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly Stopwatch elapsed = new();
    private DrawOptions? options;
    private bool practice;
    private bool introBeforePractice;
    private bool queuedReveal;
    private long acceptAfter;

    private bool CanEdit => state is Live.Ready or Live.Winner;
    private bool CanStart => CanEdit && !Frame.Blackout && Problem.Visibility != Visibility.Visible;
    private bool CanRun => CanStart || state is Live.Running or Live.Countdown or Live.SaveFailed or Live.Replay ||
        (!Frame.Blackout && state is Live.Pending or Live.MarkFailed);

    private void RestoreOnLaunch()
    {
        if (engine.Interrupted)
            Report("Предыдущий розыгрыш прерван до записи. Победитель не определён.");
        else if (engine.Snapshot.Current is { Revealed: false })
        {
            state = Live.Pending;
        }
        else if (!preferences.Restore && engine.Snapshot.Current != null)
            engine.NewSession();
        else RestoreWinner();
        UpdateControls();
    }

    private void RestoreWinner()
    {
        Frame.Numbers.Clear();
        Frame.Phase = ScenePhase.Ready;
        state = Live.Ready;
        if (engine.Snapshot.Current is { Revealed: true } result)
        {
            SetWinner(result, false);
            state = Live.Winner;
        }
    }

    private DrawOptions ReadOptions()
    {
        if (ToBox.Value < 0 || FromBox.Value < 0) throw new ArgumentException("Введите целые границы диапазона от 0 до 999 999 999.");
        if (UseCountdown.IsChecked == true && CountdownBox.Value is < 1 or > 3600)
            throw new ArgumentException("Обратный отсчёт должен быть от 1 до 3 600 секунд.");
        var timed = ModeBox.SelectedIndex == 0;
        if (timed && DurationBox.Value is < 1 or > 86400)
            throw new ArgumentException("Время вращения должно быть от 1 до 86 400 секунд.");
        int[]? manual = null;
        if (practice && ManualOverride.IsChecked == true)
        {
            var fields = ManualInput.Text.Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (fields.Any(s => !int.TryParse(s, out _)))
                throw new ArgumentException("Введите тестовые номера через пробел или запятую.");
            manual = fields.Select(int.Parse).ToArray();
        }
        return new DrawOptions(FromBox.Value, ToBox.Value, CountBox.Value, NoRepeatsBox.IsChecked == true,
            DigitsBox.Value, (string)AnimationBox.SelectedItem, timed ? DrawMode.Timed : DrawMode.Manual,
            timed ? TimeSpan.FromSeconds(DurationBox.Value) : null, practice, manual);
    }

    private void ValidateOptions()
    {
        string? reason = null;
        if (CanEdit)
        {
            try { engine.ValidateStart(ReadOptions()); }
            catch (Exception ex) { reason = ex.Message; }
        }
        else if (state == Live.SaveFailed) reason = engine.Snapshot.Error;
        else if (state == Live.MarkFailed) reason = "Результат сохранён. Не удалось записать факт показа. Повторите запись.";
        else if (state == Live.Pending) reason = "Результат сохранён и ожидает раскрытия.";
        if (Frame.Blackout && CanEdit) reason = "Для нового запуска отключите чёрный экран.";
        Problem.Text = reason;
        Problem.Visibility = VisibleIf(reason != null);
    }

    private void ShowAwayStatus()
    {
        AwayStatus.Visibility = VisibleIf(DrawPage.Visibility != Visibility.Visible && !CanEdit);
        AwayText.Text = state == Live.Revealing && stageWindow == null
            ? "Тираж записан. Откройте пульт для показа результата." : PreviewState.Text;
    }

    private void UpdateControls()
    {
        if (loading || closing) return;
        ValidateOptions();
        var running = state == Live.Running;
        var counting = state == Live.Countdown;
        var active = running || counting;
        var black = Frame.Blackout;
        var editable = CanEdit;
        var accent = ColorOf("AccentBrush");
        var amber = ColorOf("AmberBrush");
        var ink = ColorOf("Ink");
        Controls.IsEnabled = RehearsalBox.IsEnabled = TestPane.IsEnabled = editable;
        Controls.Opacity = editable ? 1 : .63;
        TestFlag.Visibility = TestPane.Visibility = VisibleIf(practice);
        RecentPane.Visibility = VisibleIf(!practice);
        ManualInput.IsEnabled = practice && ManualOverride.IsChecked == true;
        ManualOverride.IsEnabled = practice;
        RehearsalBox.Foreground = practice ? amber : ink;
        PreviewBorder.BorderBrush = practice ? amber : ColorOf("LineBrush");
        PreviewBorder.BorderThickness = new Thickness(practice ? 2 : 1);
        ReplayLast.IsEnabled = state == Live.Winner && !black;
        ReplayTest.IsEnabled = practice && ReplayLast.IsEnabled;
        DigitsBox.IsEnabled = editable;
        RestoreButton.IsEnabled = editable && !practice;
        SessionButton.IsEnabled = ClearButton.IsEnabled = editable && !practice;
        TimeOptions.Visibility = VisibleIf(ModeBox.SelectedIndex == 0);
        CountdownBox.IsEnabled = UseCountdown.IsChecked == true;
        LayoutOptions.Visibility = VisibleIf(CountBox.Value > 1);
        ProgressRow.Visibility = VisibleIf(running && options?.Mode == DrawMode.Timed);
        if (!active) TimeLeft.Text = "";
        IntroButton.IsEnabled = editable || state == Live.Replay;
        IntroButton.BorderBrush = Frame.ShowIntro ? accent : ColorOf("Stroke");
        IntroLabel.Text = Frame.ShowIntro ? "Скрыть заставку" : "Заставка";
        BlackLabel.Text = black ? "Вернуть сцену" : "Чёрный экран";
        BlackButton.Foreground = black ? amber : ink;
        StatusDot.Visibility = VisibleIf(black || active || Frame.ShowIntro || state is Live.Replay or Live.Pending);
        StatusDot.Fill = black ? amber : accent;
        var status = state switch
        {
            Live.Countdown => "Обратный отсчёт",
            Live.Running => "Идёт розыгрыш",
            Live.SaveFailed => "Ошибка записи",
            Live.MarkFailed => "Не записан показ",
            Live.Revealing => "Раскрытие результата",
            Live.Pending => "Нераскрытый тираж",
            Live.Replay => "Повтор показа",
            _ => "Предпросмотр"
        };
        if (Frame.ShowIntro) status = state == Live.Replay ? "Повтор · заставка" : "На экране — заставка";
        PreviewState.Text = black ? active ? status + " · экран скрыт" : "Чёрный экран" : status;
        ActionLabel.Text = state switch
        {
            Live.Countdown => "Отменить",
            Live.Running => "Стоп",
            Live.SaveFailed or Live.MarkFailed => "Повторить запись",
            Live.Revealing => "Раскрытие",
            Live.Pending => "Раскрыть результат",
            Live.Replay => "Завершить повтор",
            _ => practice ? "Пробный запуск" : "Старт"
        };
        ActionIcon.Data = Geometry.Parse(active || state == Live.Replay ? "M0 0 H21 V21 H0 Z" : "M0 0 L24 13 0 26 4 13 Z");
        StartButton.Background = active ? new SolidColorBrush(Color.FromRgb(255, 74, 78)) : practice ? amber : accent;
        StartButton.Foreground = active ? Brushes.White : ColorOf("BgBrush");
        StartButton.IsEnabled = CanRun;
        KeyLabel.Text = KeyName(preferences.Keys[0]);
        ShowAwayStatus();
        RefreshUpdateActions();
        if (HistoryPage.IsVisible) LoadHistory();
        if (store.BackupWarning is { } warning) Report(warning);
    }

    private void RunCommand(object sender, RoutedEventArgs e)
    {
        if (closing || Environment.TickCount64 < acceptAfter || !CanRun) return;
        acceptAfter = Environment.TickCount64 + 230;
        Shell.Focus();
        try
        {
            switch (state)
            {
                case Live.Countdown:
                    pulse.Stop();
                    sound.Silence();
                    RestoreWinner();
                    break;
                case Live.Running:
                    engine.Stop();
                    StopAccepted();
                    break;
                case Live.SaveFailed:
                    engine.RetrySave();
                    StopAccepted();
                    break;
                case Live.Pending:
                case Live.MarkFailed:
                    BeginReveal();
                    break;
                case Live.Replay:
                    engine.EndReplay();
                    RestoreWinner();
                    break;
                case Live.Ready:
                case Live.Winner:
                    BeginDraw();
                    break;
            }
        }
        catch (Exception ex) { Report(ex.Message); }
        UpdateControls();
    }

    private void BeginDraw()
    {
        options = ReadOptions();
        engine.ValidateStart(options);
        if (!SavePreferences() || !appearance.Flush())
        {
            Report("Запуск отменён. Не удалось сохранить настройки в Data. Проверьте права и свободное место.");
            return;
        }
        Frame.ShowIntro = false;
        Frame.Count = options.Count;
        Frame.Digits = options.Digits;
        Frame.GridLayout = LayoutBox.SelectedIndex == 1;
        Frame.Animation = options.Animation;
        Frame.Progress = 0;
        Frame.Numbers.Clear();
        if (UseCountdown.IsChecked == true)
        {
            Frame.Countdown = CountdownBox.Value;
            Frame.Phase = ScenePhase.Countdown;
            state = Live.Countdown;
            TimeLeft.Text = $"{Frame.Countdown} с";
            elapsed.Restart();
            pulse.Start();
            sound.Countdown();
        }
        else Spin();
    }

    private void Spin()
    {
        try { engine.Start(options!); }
        catch
        {
            pulse.Stop();
            sound.Silence();
            RestoreWinner();
            throw;
        }
        elapsed.Restart();
        state = Live.Running;
        Frame.Phase = ScenePhase.Running;
        TimeLeft.Text = "";
        ProgressScale.ScaleX = 0;
        Percent.Text = "0%";
        pulse.Start();
        sound.Spin();
    }

    private void Tick()
    {
        if (closing) return;
        try
        {
            if (state == Live.Countdown)
            {
                var left = CountdownBox.Value - elapsed.Elapsed.TotalSeconds;
                if (left > 0)
                {
                    var next = (int)Math.Ceiling(left);
                    if (Frame.Countdown != next)
                    {
                        Frame.Countdown = next;
                        TimeLeft.Text = $"{next} с";
                        sound.CountdownTick();
                    }
                    return;
                }
                Spin();
                UpdateControls();
            }
            else if (state == Live.Running && options?.Duration is { } duration)
            {
                Frame.Progress = elapsed.Elapsed / duration;
                ProgressScale.ScaleX = Frame.Progress;
                Percent.Text = $"{(int)(Frame.Progress * 100)}%";
                TimeLeft.Text = $"Осталось {Math.Max(0, Math.Ceiling((duration - elapsed.Elapsed).TotalSeconds))} с";
                engine.Tick();
                if (engine.Snapshot.Phase != DrawPhase.Running)
                {
                    StopAccepted();
                    UpdateControls();
                }
            }
            else if (state == Live.Revealing && elapsed.ElapsedMilliseconds >= 420)
            {
                pulse.Stop();
                SetWinner(engine.Snapshot.Current!, Celebrate.IsChecked == true);
            }
        }
        catch (Exception ex) { pulse.Stop(); Report(ex.Message); UpdateControls(); }
    }

    private void StopAccepted()
    {
        pulse.Stop();
        sound.Stop();
        Frame.Phase = ScenePhase.Ready;
        if (engine.Snapshot.Phase == DrawPhase.SaveFailed)
        {
            state = Live.SaveFailed;
            return;
        }
        BeginReveal();
    }

    private void BeginReveal()
    {
        state = Live.Revealing;
        Frame.ShowIntro = false;
        Frame.Phase = ScenePhase.Ready;
        elapsed.Restart();
        pulse.Start();
    }

    private void SetWinner(DrawResult result, bool celebrate)
    {
        Frame.Phase = ScenePhase.Ready;
        Frame.Animation = (string)AnimationBox.SelectedItem;
        Frame.Digits = result.Digits;
        Frame.Count = result.Numbers.Count;
        Frame.GridLayout = LayoutBox.SelectedIndex == 1;
        Frame.Numbers.Clear();
        foreach (var n in result.Numbers) Frame.Numbers.Add(n);
        Frame.Celebration = celebrate;
        Frame.Phase = ScenePhase.Winner;
        preview.InvalidateVisual();
    }

    // Only the visible TV (or the operator preview if no TV is open) can acknowledge a result.
    private void WinnerRendered()
    {
        if (state != Live.Revealing || queuedReveal || Frame.Blackout || Frame.ShowIntro || closing) return;
        queuedReveal = true;
        var id = engine.Snapshot.Current?.Id;
        var surface = stageWindow;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            queuedReveal = false;
            if (stageWindow != surface)
            {
                (stageWindow?.Content as SceneControl ?? preview).InvalidateVisual();
                return;
            }
            if (closing || Frame.Blackout || Frame.ShowIntro || state != Live.Revealing ||
                Frame.Phase != ScenePhase.Winner || engine.Snapshot.Current?.Id != id ||
                (stageWindow == null && (!preview.IsVisible || WindowState == WindowState.Minimized)) ||
                stageWindow is { IsVisible: false } or { WindowState: WindowState.Minimized }) return;
            try
            {
                engine.MarkRevealed();
            }
            catch (Exception ex)
            {
                state = Live.MarkFailed;
                Report(ex.Message);
                UpdateControls();
                return;
            }
            state = Live.Winner;
            acceptAfter = Environment.TickCount64 + 250;
            sound.Win();
            RefreshRecent();
            UpdateControls();
        });
    }

    private void Blackout(object sender, RoutedEventArgs e)
    {
        Frame.Blackout = !Frame.Blackout;
        UpdateControls();
    }

    private void Intro(object sender, RoutedEventArgs e)
    {
        if (!IntroButton.IsEnabled) return;
        Frame.ShowIntro = !Frame.ShowIntro;
        UpdateControls();
    }

    private void ToggleTest(object sender, RoutedEventArgs e)
    {
        if (!CanEdit) { RehearsalBox.IsChecked = practice; return; }
        if (practice) LeaveTest(sender, e);
        else
        {
            SavePreferences();
            engine.EnterRehearsal();
            introBeforePractice = Frame.ShowIntro;
            Frame.ShowIntro = false;
            practice = true;
            ManualOverride.IsChecked = false;
            ManualInput.Text = "";
            RestoreWinner();
            UpdateControls();
        }
    }

    private void LeaveTest(object sender, RoutedEventArgs e)
    {
        if (!practice || !CanEdit) return;
        SavePreferences();
        engine.ExitRehearsal();
        practice = false;
        loading = true;
        RehearsalBox.IsChecked = false;
        Frame.ShowIntro = introBeforePractice;
        ManualOverride.IsChecked = false;
        ManualInput.Text = "";
        ApplyPreferences();
        RestoreWinner();
        UpdateControls();
    }
}
