using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Randomizer.Core;

namespace Randomizer;

public partial class MainWindow
{
    private sealed record HistoryRow(DrawResult Draw, bool CanReplay, bool Active)
    {
        public string Number => $"№ {Draw.DrawNumber}";
        public string Session => Active ? "Текущая сессия" : $"Завершённая сессия {Draw.SessionId.ToString()[..8]}";
        public string Time => Draw.CreatedAt.LocalDateTime.ToString("HH:mm:ss");
        public string Date => Draw.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy");
        public string Range => Draw.Kind switch
        {
            DrawKind.Numbers => $"Числа · {Draw.From}–{Draw.To}", DrawKind.Names => "Имена",
            DrawKind.Photos => "Фотографии", DrawKind.Tickets => "Билеты", DrawKind.Teams => "Команды",
            DrawKind.Prizes => "Призы", DrawKind.Weighted => "Взвешенный выбор", _ => "Розыгрыш"
        };
        public string Numbers => ResultText(Draw);
        public static string ResultText(DrawResult draw)
        {
            if (!draw.Revealed) return "Не раскрыт";
            if (draw.Kind == DrawKind.Numbers) return string.Join("  ·  ", draw.Numbers.Select(draw.Format));
            var items = draw.Items ?? [];
            if (draw.Kind == DrawKind.Teams)
                return string.Join("\n", items.GroupBy(i => i.Group).Select(g => $"{g.Key} — {string.Join(", ", g.Select(i => i.Label))}"));
            return string.Join("  ·  ", items.Select(i => draw.Kind == DrawKind.Prizes && !string.IsNullOrEmpty(i.Group)
                ? $"{i.Label} — {i.Group}" : i.Label));
        }
        public string Animation => Draw.Animation;
        public string Duration => $"{Draw.Duration?.TotalSeconds:0.##} с";
    }

    private IReadOnlyList<DrawResult> history = [];
    private void RefreshRecent()
    {
        if (practice) return;
        RecentNumbers.Children.Clear();
        try
        {
            foreach (var draw in engine.History().Reverse().Where(x => x.Revealed).Take(5))
            {
                RecentNumbers.Children.Add(new TextBlock
                {
                    Text = HistoryRow.ResultText(draw).Replace("\n", " · "), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 350,
                    FontSize = 23, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 32, 0),
                    Foreground = ColorOf(RecentNumbers.Children.Count == 0 ? "AccentBrush" : "MutedBrush")
                });
            }
            if (RecentNumbers.Children.Count == 0)
                RecentNumbers.Children.Add(new TextBlock { Text = "—", Foreground = ColorOf("MutedBrush") });
        }
        catch (Exception ex) { Report($"Не удалось прочитать историю. {ex.Message}"); }
    }

    private void LoadHistory()
    {
        try { history = engine.AllHistory(); }
        catch (Exception ex) { history = []; Report($"Не удалось прочитать историю. {ex.Message}"); }
        LoadSummary();
        FilterHistory();
    }

    private void FilterHistory()
    {
        var selection = (HistoryList.SelectedItem as HistoryRow)?.Draw.Id;
        DateFilter.Visibility = VisibleIf(Period.SelectedIndex == 3);
        Placeholder.Visibility = VisibleIf(Search.Text.Length == 0);
        var number = Search.Text.Trim();
        var parsed = int.TryParse(number, out var value);
        var terms = number.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var dateOk = DateTime.TryParseExact(DateFilter.Text.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var specificDate);
        DateTime? day = Period.SelectedIndex switch
        {
            1 => DateTime.Today, 2 => DateTime.Today.AddDays(-1), 3 => specificDate, _ => null
        };
        bool allow = CanEdit && !practice && !Frame.Blackout;
        var active = engine.Snapshot.SessionId;
        var rows = history.Reverse()
            .Where(x => day == null || x.CreatedAt.LocalDateTime.Date == day)
            .Where(x => number.Length == 0 || x.Revealed && (x.Kind == DrawKind.Numbers
                ? parsed && x.Numbers.Contains(value)
                : (x.Items ?? []).Any(i => terms.All(term => ($"{i.Group} {i.Label}").Contains(term, StringComparison.OrdinalIgnoreCase)))))
            .Select(x => new HistoryRow(x, allow && x.Revealed, x.SessionId == active)).ToArray();
        HistoryList.ItemsSource = rows;
        HistoryList.SelectedItem = rows.FirstOrDefault(x => x.Draw.Id == selection) ?? rows.FirstOrDefault();
        Total.Text = $"Тиражей — {rows.Length}";
        EmptyHistory.Text = Period.SelectedIndex == 3 && !dateOk ? "Введите дату в формате ДД.ММ.ГГГГ" :
            history.Count == 0 ? "В истории пока нет тиражей" : "По этим параметрам ничего не найдено";
        EmptyHistory.Visibility = VisibleIf(rows.Length == 0);
        RepeatSelection.IsEnabled = HistoryList.SelectedItem is HistoryRow { CanReplay: true };
        ClearButton.IsEnabled = CanEdit && !practice && history.Any(d => d.SessionId != active);
    }

    private void SelectRecord(object sender, SelectionChangedEventArgs e)
    {
        var row = HistoryList.SelectedItem as HistoryRow;
        RepeatSelection.IsEnabled = row?.CanReplay == true;
        SelectedDraw.Text = row == null ? "" : $"Тираж {row.Number}     {row.Numbers}";
    }

    private void InspectRecord(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not HistoryRow row) return;
        Dialog.Show(this, $"Тираж {row.Number}", $"{row.Session}\n{row.Date}   {row.Time}\n" +
            $"{row.Range}  ·  {row.Animation}  ·  {row.Duration}\n\n{row.Numbers}");
    }

    private void RepeatRecord(object sender, RoutedEventArgs e)
    {
        var row = (sender as Button)?.DataContext as HistoryRow ?? HistoryList.SelectedItem as HistoryRow;
        if (row?.CanReplay == true && !practice) Replay(row.Draw);
    }

    private void RepeatLast(object sender, RoutedEventArgs e)
    {
        if (state == Live.Winner && engine.Snapshot.Current is { } draw) Replay(draw);
    }

    private void Replay(DrawResult draw)
    {
        if (!CanEdit || !draw.Revealed || Frame.Blackout) return;
        try
        {
            if (!engine.Replay(draw.Id)) { Report("Тираж не найден в истории."); return; }
            state = Live.Replay;
            Frame.ShowIntro = false;
            ShowPage(DrawTab);
            SetWinner(engine.Snapshot.Current!, Celebrate.IsChecked == true);
            sound.Win();
            UpdateControls();
        }
        catch (Exception ex) { Report($"Не удалось повторить показ. {ex.Message}"); }
    }

    private void NewSession(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || practice || !Dialog.Show(this, "Новая сессия",
            "Начать с пустым пулом исключённых номеров? История предыдущей сессии останется доступной.", "Начать")) return;
        try
        {
            engine.NewSession();
            RestoreWinner();
            RefreshRecent();
            UpdateControls();
            ShowPage(DrawTab);
        }
        catch (Exception ex) { Report($"Не удалось начать сессию. {ex.Message}"); }
    }

    private void ClearPast(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || practice || !Dialog.Show(this, "Очистка истории",
            "Удалить тиражи всех завершённых сессий? История и пул текущей сессии сохранятся.", "Удалить")) return;
        try { engine.DeleteCompletedSessions(); LoadHistory(); }
        catch (Exception ex) { Report($"Не удалось очистить историю. {ex.Message}"); }
    }
}
