using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    private int lastKindIndex;
    private bool changingKind;
    private static readonly Randomizer.Core.DrawKind[] Kinds = [DrawKind.Numbers, DrawKind.Numbers, DrawKind.Names, DrawKind.Photos, DrawKind.Tickets, DrawKind.Teams, DrawKind.Prizes, DrawKind.Weighted];
    private readonly List<DrawEntry> photoEntries = [];

    private void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || changingKind || KindBox.SelectedIndex < 0) return;
        if (!practice && lastKindIndex >= 2 && CurrentEntryTextValid(lastKindIndex)) preferences.EntriesByKind[lastKindIndex.ToString()] = lastKindIndex == 3
            ? string.Join("\n", photoEntries.Select(x => x.Label + "\t" + x.ImagePath)) : EntriesInput.Text;
        changingKind = true;
        if (KindBox.SelectedIndex == 0) CountBox.Text = "1";
        else if (KindBox.SelectedIndex == 1 && CountBox.Value < 2) CountBox.Text = "2";
        changingKind = false;
        var kind = Kinds[KindBox.SelectedIndex];
        if (state == Live.Ready) Frame.Kind = kind.ToString();
        lastKindIndex = KindBox.SelectedIndex;
        EntriesInput.Text = preferences.EntriesByKind.TryGetValue(lastKindIndex.ToString(), out var saved) && lastKindIndex != 3 ? saved : "";
        if (lastKindIndex == 3)
        {
            photoEntries.Clear();
            if (preferences.EntriesByKind.TryGetValue("3", out var photoSaved))
                foreach (var row in photoSaved.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                { var parts = row.Split('\t', 2); if (parts.Length == 2 && ResolvePhoto(parts[1]) != null) photoEntries.Add(new DrawEntry(parts[0], parts[1])); }
            PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
        }
        NumberOptions.Visibility = VisibleIf(kind == DrawKind.Numbers);
        EntryOptions.Visibility = VisibleIf(kind != DrawKind.Numbers);
        TeamsOptions.Visibility = VisibleIf(kind == DrawKind.Teams);
        PrizeOptions.Visibility = VisibleIf(kind == DrawKind.Prizes);
        ChoosePhotos.Visibility = VisibleIf(kind == DrawKind.Photos);
        PhotoList.Visibility = RemovePhoto.Visibility = VisibleIf(kind == DrawKind.Photos);
        EntriesInput.Visibility = VisibleIf(kind != DrawKind.Photos);
        EntryHint.Text = kind switch
        {
            DrawKind.Photos => "Добавьте изображения. Подпись формируется из имени файла.",
            DrawKind.Tickets => "Билеты — текстовые значения. Сохраняются префиксы и ведущие нули.",
            DrawKind.Teams => "Введите участников по одному в строке. Все участники попадут в команды.",
            DrawKind.Prizes => "Введите призы по одному в строке; укажите получателя.",
            DrawKind.Weighted => "Имя и положительный целый вес: Имя | Вес. Один вариант на строку.",
            _ => "Введите имена по одному в строке. Лимит — 100 строк, 80 символов на имя."
        };
        UpdateControls();
        ScheduleSave();
    }

    private void ChoosePhotoFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" };
        if (dialog.ShowDialog(this) != true) return;
        ImportPhotoFiles(dialog.FileNames);
    }

    private void ImportPhotoFiles(IEnumerable<string> files)
    {
        var allowed = new HashSet<string>([".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"], StringComparer.OrdinalIgnoreCase);
        foreach (var source in files)
        {
            if (photoEntries.Count >= 100) break;
            try
            {
                var folder = Path.Combine(dataPath, "Photos"); Directory.CreateDirectory(folder);
                var extension = Path.GetExtension(source);
                if (!allowed.Contains(extension)) continue;
                var decoder = BitmapDecoder.Create(new Uri(Path.GetFullPath(source)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0) continue;
                using var input = File.OpenRead(source);
                var hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
                if (photoEntries.Any(x => x.ImagePath?.Contains(hash + extension, StringComparison.OrdinalIgnoreCase) == true)) continue;
                var name = hash + extension.ToLowerInvariant();
                var destination = Path.Combine(folder, name);
                if (!File.Exists(destination)) File.Copy(source, destination);
                var label = Path.GetFileNameWithoutExtension(source);
                if (label.Length > 80) label = label[..80];
                photoEntries.Add(new DrawEntry(label, Path.Combine("Photos", name)));
            }
            catch (Exception ex) { Report($"Пропущен файл {Path.GetFileName(source)}. {ex.Message}"); }
        }
        PhotoList.ItemsSource = null; PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
        UpdateControls(); ScheduleSave();
    }

    private bool CurrentEntryTextValid(int index)
    {
        if (index == 3) return photoEntries.Count <= 100 && photoEntries.All(x => x.Label.Length is >= 1 and <= 80 && ResolvePhoto(x.ImagePath) != null);
        var rows = EntriesInput.Text.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (rows.Length > 100) return false;
        if (index == 7) return rows.All(row =>
        {
            var parts = row.Split('|', 2, StringSplitOptions.TrimEntries);
            return parts.Length == 2 && parts[0].Length is >= 1 and <= 80 && int.TryParse(parts[1], out var weight) && weight > 0;
        });
        return rows.All(row => row.Length is >= 1 and <= 80);
    }

    private void RemoveSelectedPhoto(object sender, RoutedEventArgs e)
    {
        var index = PhotoList.SelectedIndex;
        if (index < 0 || index >= photoEntries.Count) return;
        photoEntries.RemoveAt(index); PhotoList.ItemsSource = null; PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
        UpdateControls(); ScheduleSave();
    }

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
        Frame.SessionSummary = false;
        Frame.Numbers.Clear();
        Frame.Phase = ScenePhase.Ready;
        state = Live.Ready;
        Frame.Kind = Kinds[Math.Clamp(KindBox.SelectedIndex, 0, Kinds.Length - 1)].ToString();
        if (engine.Snapshot.Current is { Revealed: true } result)
        {
            SetWinner(result, false);
            state = Live.Winner;
        }
    }

    private DrawOptions ReadOptions()
    {
        var kind = Kinds[Math.Clamp(KindBox.SelectedIndex, 0, Kinds.Length - 1)];
        var numeric = kind == DrawKind.Numbers;
        if (numeric && (ToBox.Value < 0 || FromBox.Value < 0)) throw new ArgumentException("Введите целые границы диапазона от 0 до 999 999 999.");
        if (UseCountdown.IsChecked == true && CountdownBox.Value is < 1 or > 3600)
            throw new ArgumentException("Обратный отсчёт должен быть от 1 до 3 600 секунд.");
        var timed = ModeBox.SelectedIndex == 0;
        if (timed && DurationBox.Value is < 1 or > 86400)
            throw new ArgumentException("Время вращения должно быть от 1 до 86 400 секунд.");
        int[]? manual = null;
        if (numeric && practice && ManualOverride.IsChecked == true)
        {
            var fields = ManualInput.Text.Split([' ', ',', ';', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (fields.Any(s => !int.TryParse(s, out _)))
                throw new ArgumentException("Введите тестовые номера через пробел или запятую.");
            manual = fields.Select(int.Parse).ToArray();
        }
        IReadOnlyList<DrawEntry>? entries = null;
        string? participant = null;
        if (kind != DrawKind.Numbers)
        {
            var rows = EntriesInput.Text.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (kind == DrawKind.Photos)
            {
                if (photoEntries.Count is < 1 or > 100) throw new ArgumentException("Добавьте от 1 до 100 фотографий.");
                entries = photoEntries.ToArray();
            }
            else
            {
            if (rows.Length is < 1 or > 100) throw new ArgumentException("Введите от 1 до 100 строк.");
            var list = new List<DrawEntry>();
            foreach (var raw in rows)
            {
                var label = raw; var weight = 1;
                if (kind == DrawKind.Weighted)
                {
                    var parts = raw.Split('|', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length != 2 || !int.TryParse(parts[1], out weight) || weight < 1) throw new ArgumentException("Для взвешенного выбора используйте «Имя | положительный вес».");
                    label = parts[0];
                }
                if (label.Length is < 1 or > 80) throw new ArgumentException("Имя должно содержать от 1 до 80 символов.");
                list.Add(new DrawEntry(label, null, weight));
            }
            entries = list;
            }
            if (kind == DrawKind.Prizes) { participant = ParticipantInput.Text.Trim(); if (participant.Length is < 1 or > 80) throw new ArgumentException("Укажите имя получателя (до 80 символов)."); }
        }
        return new DrawOptions(numeric ? FromBox.Value : 0, numeric ? ToBox.Value : 0, numeric ? CountBox.Value : 1, NoRepeatsBox.IsChecked == true,
            DigitsBox.Value, (string)AnimationBox.SelectedItem, timed ? DrawMode.Timed : DrawMode.Manual,
            timed ? TimeSpan.FromSeconds(DurationBox.Value) : null, practice, numeric ? manual : null, kind, entries, TeamCountBox.Value, participant);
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
        var numeric = KindBox.SelectedIndex < 2;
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
        LayoutOptions.Visibility = VisibleIf(numeric && CountBox.Value > 1);
        NoRepeatsBox.Visibility = VisibleIf(KindBox.SelectedIndex != 5);
        NumbersHeader.Visibility = VisibleIf(numeric);
        ManualOverride.Visibility = VisibleIf(practice && numeric);
        ManualInput.Visibility = VisibleIf(practice && numeric && ManualOverride.IsChecked == true);
        CountBox.IsEnabled = editable;
        EntriesInput.IsEnabled = editable;
        ParticipantInput.IsEnabled = editable;
        TeamCountBox.IsEnabled = editable;
        ChoosePhotos.IsEnabled = editable;
        ProgressRow.Visibility = VisibleIf(running && options?.Mode == DrawMode.Timed);
        if (!active) TimeLeft.Text = "";
        IntroButton.IsEnabled = editable || state == Live.Replay || active || state == Live.Revealing;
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
        if (state == Live.Replay && Frame.SessionSummary) status = "Итоги сессии";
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
        if (state == Live.Replay && Frame.SessionSummary) ActionLabel.Text = "Завершить показ";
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
        acceptAfter = Environment.TickCount64 + 90;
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
        Frame.Kind = options.Kind.ToString();
        Frame.Candidates = options.Kind == DrawKind.Numbers ? [] : engine.AvailableEntries(options)
            .Select(x => new SceneItem(x.Label, ResolvePhoto(x.ImagePath), null)).ToArray();
        Frame.Results = [];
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
        }
        catch (Exception ex) { pulse.Stop(); Report(ex.Message); UpdateControls(); }
    }

    private void StopAccepted()
    {
        pulse.Stop();
        sound.Stop();
        if (engine.Snapshot.Phase == DrawPhase.SaveFailed)
        {
            Frame.Phase = ScenePhase.Ready;
            state = Live.SaveFailed;
            return;
        }
        BeginReveal();
    }

    private void BeginReveal()
    {
        state = Live.Revealing;
        Frame.ShowIntro = false;
        SetWinner(engine.Snapshot.Current!, Celebrate.IsChecked == true);
    }

    private void SetWinner(DrawResult result, bool celebrate)
    {
        Frame.Kind = result.Kind.ToString();
        Frame.Animation = (string)AnimationBox.SelectedItem;
        Frame.Digits = result.Digits;
        Frame.Count = result.Numbers.Count;
        Frame.GridLayout = LayoutBox.SelectedIndex == 1;
        Frame.Numbers.Clear();
        foreach (var n in result.Numbers) Frame.Numbers.Add(n);
        Frame.Results = result.Items?.Select(x => new SceneItem(x.Label, ResolvePhoto(x.ImagePath), x.Group)).ToArray() ?? [];
        Frame.Celebration = celebrate;
        Frame.Phase = ScenePhase.Winner;
        preview.InvalidateVisual();
    }

    private string? ResolvePhoto(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        try
        {
            var root = Path.GetFullPath(Path.Combine(dataPath, "Photos"));
            var path = Path.GetFullPath(Path.Combine(dataPath, relative));
            return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException) { return null; }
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
