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
    private CancellationTokenSource? photoLoadCts;
    private bool photoPreparing;
    private bool photoImporting;
    private static readonly Randomizer.Core.DrawKind[] Kinds = [DrawKind.Numbers, DrawKind.Numbers, DrawKind.Names, DrawKind.Photos, DrawKind.Tickets, DrawKind.Teams, DrawKind.Prizes];
    private readonly List<DrawEntry> photoEntries = [];
    private readonly HashSet<string> unavailablePhotoPaths = new(StringComparer.OrdinalIgnoreCase);

    private void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || changingKind || KindBox.SelectedIndex < 0) return;
        if (photoImporting && KindBox.SelectedIndex != lastKindIndex)
        {
            changingKind = true;
            KindBox.SelectedIndex = lastKindIndex;
            changingKind = false;
            return;
        }
        if (!practice && lastKindIndex >= 0)
        {
            if (IsTextKind(lastKindIndex)) preferences.TextAnimation = AnimationBox.SelectedItem as string ?? preferences.TextAnimation;
            else preferences.Animation = AnimationBox.SelectedItem as string ?? preferences.Animation;
        }
        if (!practice && lastKindIndex >= 2 && CurrentEntryTextValid(lastKindIndex)) preferences.EntriesByKind[lastKindIndex.ToString()] = lastKindIndex == 3
            ? string.Join("\n", photoEntries.Select(x => x.Label + "\t" + x.ImagePath)) : EntriesInput.Text;
        changingKind = true;
        if (KindBox.SelectedIndex == 0) CountBox.Text = "1";
        else if (KindBox.SelectedIndex == 1 && CountBox.Value < 2) CountBox.Text = "2";
        changingKind = false;
        var kind = Kinds[KindBox.SelectedIndex];
        if (state == Live.Ready) Frame.Kind = kind.ToString();
        TextSpeedOptions.Visibility = VisibleIf(IsTextKind(KindBox.SelectedIndex));
        if (state == Live.Ready && kind == DrawKind.Numbers) Frame.Digits = Math.Max(1, ToBox.Value.ToString().Length);
        loading = true;
        AnimationBox.ItemsSource = IsTextKind(KindBox.SelectedIndex) ? DrawAnimations.Text : DrawAnimations.Numeric;
        AnimationBox.SelectedItem = IsTextKind(KindBox.SelectedIndex) ? preferences.TextAnimation : preferences.Animation;
        if (AnimationBox.SelectedIndex < 0) AnimationBox.SelectedIndex = 0;
        if (state == Live.Ready) Frame.Animation = (string)AnimationBox.SelectedItem;
        loading = false;
        lastKindIndex = KindBox.SelectedIndex;
        EntriesInput.Text = preferences.EntriesByKind.TryGetValue(lastKindIndex.ToString(), out var saved) && lastKindIndex != 3 ? saved : "";
        if (lastKindIndex == 3)
        {
            LoadSavedPhotoEntries();
            _ = PreloadPhotoEntriesAsync();
        }
        else
        {
            CancelPhotoLoading();
            _ = Frame.Photos.PreloadAsync([]);
        }
        NumberOptions.Visibility = VisibleIf(kind == DrawKind.Numbers);
        EntryOptions.Visibility = VisibleIf(kind != DrawKind.Numbers);
        TeamsOptions.Visibility = VisibleIf(kind == DrawKind.Teams);
        TeamNamesPanel.Visibility = RenameTeamsButton.Visibility = VisibleIf(kind == DrawKind.Teams);
        PrizeOptions.Visibility = VisibleIf(kind == DrawKind.Prizes);
        ChoosePhotos.Visibility = VisibleIf(kind == DrawKind.Photos);
        PhotoList.Visibility = RemovePhoto.Visibility = VisibleIf(kind == DrawKind.Photos);
        ShowPhotoNamesBox.Visibility = PhotoLoadStatus.Visibility = VisibleIf(kind == DrawKind.Photos);
        EntriesInput.Visibility = VisibleIf(kind != DrawKind.Photos);
        EntryHint.Text = kind switch
        {
            DrawKind.Photos => "Добавьте изображения. Подпись формируется из имени файла.",
            DrawKind.Tickets => "Билеты — текстовые значения. Сохраняются префиксы и ведущие нули.",
            DrawKind.Teams => "Введите участников по одному в строке. Все участники попадут в команды.",
            DrawKind.Prizes => "Введите призы по одному в строке; укажите получателя.",
            _ => "Введите имена по одному в строке. Лимит — 100 строк, 80 символов на имя."
        };
        UpdateControls();
        ScheduleSave();
    }

    private static bool IsTextKind(int index) => index >= 2 && index != 3;

    private void LoadSavedPhotoEntries()
    {
        photoEntries.Clear();
        if (preferences.EntriesByKind.TryGetValue("3", out var photoSaved))
            foreach (var row in photoSaved.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = row.Split('\t', 2);
                if (parts.Length == 2 && parts[0].Length <= 80)
                    photoEntries.Add(new DrawEntry(parts[0], parts[1]));
            }
        PhotoList.ItemsSource = null;
        PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
    }

    private async Task PreloadPhotoEntriesAsync()
    {
        photoLoadCts?.Cancel(); photoLoadCts?.Dispose();
        var source = new CancellationTokenSource(); photoLoadCts = source;
        var snapshot = photoEntries.ToArray();
        photoPreparing = snapshot.Length > 0;
        UpdateControls();
        if (PhotoLoadStatus != null) PhotoLoadStatus.Text = snapshot.Length == 0 ? "Нет фотографий" : "Загрузка фотографий…";
        var progress = new Progress<(int Completed, int Total)>(p =>
        {
            if (ReferenceEquals(photoLoadCts, source) && PhotoLoadStatus != null)
                PhotoLoadStatus.Text = $"Загружено превью: {p.Completed} из {p.Total}";
        });
        try
        {
            var failed = await Frame.Photos.PreloadAsync(snapshot.Select(x => ResolvePhoto(x.ImagePath)), source.Token, progress);
            if (!ReferenceEquals(photoLoadCts, source) || source.IsCancellationRequested) return;
            unavailablePhotoPaths.Clear();
            var failedSet = failed.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var skipped = snapshot.Where(x => x.ImagePath == null || ResolvePhoto(x.ImagePath) is not { } path || failedSet.Contains(path)).ToArray();
            foreach (var item in skipped) if (item.ImagePath != null) unavailablePhotoPaths.Add(item.ImagePath);
            if (skipped.Length > 0)
            {
                if (PhotoLoadStatus != null) PhotoLoadStatus.Text = $"Ошибка: {skipped.Length} фото. Удалите или исправьте: " + string.Join(", ", skipped.Select(x => x.Label));
                Report($"Не удалось загрузить фото. Они остались в списке: {SkippedNames(skipped.Select(x => x.Label), skipped.Length)}");
            }
            else
            {
                unavailablePhotoPaths.Clear();
                if (PhotoLoadStatus != null) PhotoLoadStatus.Text = $"Готово: {photoEntries.Count} фото";
            }
            UpdateControls();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(photoLoadCts, source))
            {
                photoPreparing = false;
                photoLoadCts.Dispose(); photoLoadCts = null;
                UpdateControls();
            }
        }
    }

    private void CancelPhotoLoading()
    {
        photoLoadCts?.Cancel();
        photoLoadCts?.Dispose();
        photoLoadCts = null;
        photoPreparing = false;
        if (!closing) UpdateControls();
    }

    private async void ChoosePhotoFiles(object sender, RoutedEventArgs e)
    {
        if (photoImporting || closing) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "Изображения|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.tif;*.tiff;*.webp;*.heic;*.heif" };
        if (dialog.ShowDialog(this) != true) return;
        await ImportPhotoFiles(dialog.FileNames);
    }

    private async Task ImportPhotoFiles(IEnumerable<string> files)
    {
        var allowed = new HashSet<string>([".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".heic", ".heif"], StringComparer.OrdinalIgnoreCase);
        var sources = files.ToArray();
        var skipped = new List<string>();
        var duplicates = new List<string>();
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        photoImporting = true;
        photoPreparing = true;
        UpdateControls();
        for (int i = 0; i < sources.Length; i++)
        {
            if (KindBox.SelectedIndex != 3 || closing) break;
            var source = sources[i];
            if (photoEntries.Count >= 100)
            { skipped.AddRange(sources.Skip(i).Select(source => Path.GetFileName(source) ?? source)); break; }
            if (PhotoLoadStatus != null) PhotoLoadStatus.Text = $"Импорт {i + 1} из {sources.Length}…";
            try
            {
                var extension = Path.GetExtension(source).ToLowerInvariant();
                if (!allowed.Contains(extension)) { skipped.Add(Path.GetFileName(source)); continue; }
                var entry = await Task.Run(() => ImportOnePhoto(source, extension));
                if (KindBox.SelectedIndex != 3 || closing) break;
                if (!photoEntries.Any(x => string.Equals(x.ImagePath, entry.ImagePath, StringComparison.OrdinalIgnoreCase)))
                { photoEntries.Add(entry); if (entry.ImagePath != null) added.Add(entry.ImagePath); }
                else duplicates.Add(Path.GetFileName(source));
            }
            catch (Exception ex) { skipped.Add(Path.GetFileName(source)); Report($"Пропущен файл {Path.GetFileName(source)}. {ex.Message}"); }
        }
        if (closing) { photoImporting = false; photoPreparing = false; return; }
        PhotoList.ItemsSource = null; PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
        ScheduleSave();
        await PreloadPhotoEntriesAsync();
        var rejected = photoEntries.Where(x => x.ImagePath != null && added.Contains(x.ImagePath) && unavailablePhotoPaths.Contains(x.ImagePath)).ToArray();
        if (rejected.Length > 0)
        {
            photoEntries.RemoveAll(x => rejected.Contains(x));
            foreach (var item in rejected) if (item.ImagePath != null) unavailablePhotoPaths.Remove(item.ImagePath);
            PhotoList.ItemsSource = null; PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
            ScheduleSave();
            await PreloadPhotoEntriesAsync();
            skipped.AddRange(rejected.Select(x => x.Label));
        }
        photoImporting = false;
        photoPreparing = false;
        UpdateControls();
        if (duplicates.Count > 0) skipped.AddRange(duplicates.Select(x => $"дубликат {x}"));
        if (skipped.Count > 0) Report($"Пропущено файлов — {skipped.Count}. {SkippedNames(skipped, skipped.Count)}");
    }

    private static string SkippedNames(IEnumerable<string> names, int count)
    {
        var first = names.Take(3).ToArray();
        var rest = Math.Max(0, count - first.Length);
        return string.Join(", ", first) + (rest > 0 ? $" и ещё {rest}" : "");
    }

    private DrawEntry ImportOnePhoto(string source, string extension)
    {
        var folder = Path.Combine(dataPath, "Photos"); Directory.CreateDirectory(folder);
        using var input = File.OpenRead(source);
        var hash = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        var name = hash + extension;
        var destination = Path.Combine(folder, name);
        if (!File.Exists(destination)) File.Copy(source, destination);
        var label = Path.GetFileNameWithoutExtension(source);
        if (label.Length > 80) label = label[..80];
        return new DrawEntry(label, Path.Combine("Photos", name));
    }

    private bool CurrentEntryTextValid(int index)
    {
        if (index == 3) return photoEntries.Count <= 100 && photoEntries.All(x => x.Label.Length is >= 1 and <= 80 && ResolvePhoto(x.ImagePath) != null);
        var rows = EntriesInput.Text.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (rows.Length > 100) return false;
        return rows.All(row => row.Length is >= 1 and <= 80);
    }

    private void RemoveSelectedPhoto(object sender, RoutedEventArgs e)
    {
        if (photoImporting || closing) return;
        var index = PhotoList.SelectedIndex;
        if (index < 0 || index >= photoEntries.Count) return;
        photoEntries.RemoveAt(index); PhotoList.ItemsSource = null; PhotoList.ItemsSource = photoEntries.Select(x => x.Label).ToArray();
        unavailablePhotoPaths.Clear();
        _ = PreloadPhotoEntriesAsync();
        UpdateControls(); ScheduleSave();
    }

    private bool CanEdit => state is Live.Ready or Live.Winner;
    private bool CanStart => CanEdit && (KindBox.SelectedIndex != 3 || !photoPreparing && !photoImporting) && !Frame.Blackout && Problem.Visibility != Visibility.Visible;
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
        else if (projectSession == null && !preferences.Restore && engine.Snapshot.Current != null)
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
                var label = raw;
                if (label.Length is < 1 or > 80) throw new ArgumentException("Имя должно содержать от 1 до 80 символов.");
                list.Add(new DrawEntry(label));
            }
            entries = list;
            }
            if (kind == DrawKind.Prizes) { participant = ParticipantInput.Text.Trim(); if (participant.Length is < 1 or > 80) throw new ArgumentException("Укажите имя получателя (до 80 символов)."); }
        }
        return new DrawOptions(numeric ? FromBox.Value : 0, numeric ? ToBox.Value : 0, numeric ? CountBox.Value : 1, NoRepeatsBox.IsChecked == true,
            numeric ? Math.Max(1, ToBox.Value.ToString().Length) : 1, (string)AnimationBox.SelectedItem, timed ? DrawMode.Timed : DrawMode.Manual,
            timed ? TimeSpan.FromSeconds(DurationBox.Value) : null, practice, numeric ? manual : null, kind, entries, TeamCountBox.Value, participant,
            kind == DrawKind.Teams ? teamNameValues.Take(TeamCountBox.Value).Select(x => x ?? "").ToArray() : null);
    }

    private void ValidateOptions()
    {
        string? reason = null;
        if (CanEdit)
        {
            try { engine.ValidateStart(ReadOptions()); }
            catch (Exception ex) { reason = ex.Message; }
            if (reason == null && KindBox.SelectedIndex == 3 && !PhotoSetReady())
                reason = photoPreparing ? "Загружаются фото. Дождитесь окончания подготовки." : "Подготовьте все фото или удалите недоступные из списка.";
        }
        else if (state == Live.SaveFailed) reason = engine.Snapshot.Error;
        else if (state == Live.MarkFailed) reason = "Результат сохранён. Не удалось записать факт показа. Повторите запись.";
        else if (state == Live.Pending) reason = "Результат сохранён и ожидает раскрытия.";
        if (Frame.Blackout && CanEdit) reason = "Для нового запуска отключите чёрный экран.";
        Problem.Text = reason;
        Problem.Visibility = VisibleIf(reason != null);
    }

    private bool PhotoSetReady() => photoEntries.Count is >= 1 and <= 100 && photoEntries.All(x =>
        x.ImagePath != null && !unavailablePhotoPaths.Contains(x.ImagePath) && Frame.Photos.GetPreview(ResolvePhoto(x.ImagePath)) != null);

    private void ShowAwayStatus()
    {
        AwayStatus.Visibility = VisibleIf(DrawPage.Visibility != Visibility.Visible && !CanEdit && !(HistoryPage.IsVisible && ShowingSummary));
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
        Controls.IsEnabled = RehearsalBox.IsEnabled = TestPane.IsEnabled = editable && !photoImporting;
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
        ChoosePhotos.IsEnabled = RemovePhoto.IsEnabled = editable && !photoImporting;
        var current = engine.Snapshot.Current;
        RenameTeamsButton.IsEnabled = editable && current is { Revealed: true, Kind: DrawKind.Teams } &&
            engine.Snapshot.Options?.TeamCount == TeamCountBox.Value;
        ProgressRow.Visibility = VisibleIf(running && options?.Mode == DrawMode.Timed);
        if (!active) TimeLeft.Text = "";
        IntroButton.IsEnabled = editable || state == Live.Replay || active || state == Live.Revealing;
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
        QueueProjectSave();
        if (HistoryPage.IsVisible) RefreshHistoryActions();
        if (store.BackupWarning is { } warning) Report(warning);
    }

    private void RunCommand(object sender, RoutedEventArgs e)
    {
        if (closing || !(state == Live.Replay && Frame.SessionSummary) && Environment.TickCount64 < acceptAfter || !CanRun) return;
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
                    if (ShowingSummary) EndSummary();
                    else { engine.EndReplay(); RestoreWinner(); }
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
        if (options.Kind == DrawKind.Photos && !PhotoSetReady())
            throw new ArgumentException("Дождитесь загрузки всех фото или удалите недоступные из списка.");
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
        Frame.TextSpeed = (int)Math.Round(TextSpeedSlider.Value);
        if (options.Kind == DrawKind.Numbers) Frame.StartNumberAnimation(options.From, options.To);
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

    private void RenameTeams(object sender, RoutedEventArgs e)
    {
        var snapshot = engine.Snapshot;
        if (snapshot.Current is not { Revealed: true, Kind: DrawKind.Teams } current ||
            snapshot.Options?.TeamCount != TeamCountBox.Value || !RenameTeamsButton.IsEnabled) return;
        CaptureTeamNames();
        try
        {
            var renamed = engine.RenameCurrentTeams(teamNameValues.Take(TeamCountBox.Value).ToArray());
            SetWinner(renamed, Celebrate.IsChecked == true);
            RefreshRecent();
            if (HistoryPage.IsVisible) LoadHistory();
            UpdateControls();
        }
        catch (Exception ex) { Report($"Не удалось применить названия команд. {ex.Message}"); }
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
            if (HistoryPage.IsVisible) LoadHistory();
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

    private void RenderIntroButton() =>
        RenderOutputButton(IntroButton, IntroPill, IntroState, Frame.ShowIntro, "Заставка",
            Frame.ShowIntro ? "Скрыть заставку" : "Показать заставку");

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
