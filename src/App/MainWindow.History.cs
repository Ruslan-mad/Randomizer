using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Randomizer.Core;

namespace Randomizer;

public partial class MainWindow
{
    private sealed record HistoryGroup(Guid SessionId, DrawKind Kind, bool Active,
        string Session, string Time, DrawResult[] Draws, string Results, string Count) : INotifyPropertyChanged
    {
        public string Title => SummaryLabel(Kind);
        public bool CanShow { get; private set; }
        public bool IsShowing { get; private set; }
        public string SummaryAction => IsShowing ? "Скрыть итоги" : "Показать итоги";
        public event PropertyChangedEventHandler? PropertyChanged;
        public void UpdateAction(bool enabled, bool showing)
        {
            if (CanShow == enabled && IsShowing == showing) return;
            CanShow = enabled;
            IsShowing = showing;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
        public Visibility ShowAction => Active ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record HistoryDetail(DrawResult Draw, bool CanReplay)
    {
        public string Title => $"Тираж № {Draw.DrawNumber}";
        public string Time => Draw.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy  HH:mm:ss");
        public string Results => ResultText(Draw);
    }

    private static string ResultText(DrawResult draw)
    {
        if (!draw.Revealed) return "Не раскрыт";
        if (draw.Kind == DrawKind.Numbers) return string.Join("  ·  ", draw.Numbers.Select(draw.Format));
        var items = draw.Items ?? [];
        if (draw.Kind == DrawKind.Teams)
            return string.Join("\n", items.GroupBy(i => i.Group).Select(g => $"{g.Key} — {string.Join(", ", g.Select(i => i.Label))}"));
        return string.Join("  ·  ", items.Select(i => draw.Kind == DrawKind.Prizes && !string.IsNullOrEmpty(i.Group)
            ? $"{i.Label} — {i.Group}" : i.Label));
    }

    private static string CountLabel(int n, string one, string two, string many)
    {
        var word = (n % 100 is >= 11 and <= 14) ? many : (n % 10) switch { 1 => one, 2 or 3 or 4 => two, _ => many };
        return $"{n} {word}";
    }

    private (Guid Session, DrawKind Kind)? detailKey;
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
                    Text = ResultText(draw).Replace("\n", " · "), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 350,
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

        FilterHistory();
    }

    private void FilterHistory()
    {
        DateFilter.Visibility = VisibleIf(Period.SelectedIndex == 3);
        Placeholder.Visibility = VisibleIf(Search.Text.Length == 0);
        string query = Search.Text.Trim();
        bool parsed = int.TryParse(query, out int number);
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool dateOk = DateTime.TryParseExact(DateFilter.Text.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var specificDate);
        DateTime? day = Period.SelectedIndex switch
        {
            1 => DateTime.Today, 2 => DateTime.Today.AddDays(-1), 3 => specificDate, _ => null
        };
        Guid active = engine.Snapshot.SessionId;
        var rows = new List<HistoryGroup>();
        var sessions = history.Where(d => !d.Rehearsal).GroupBy(d => d.SessionId)
            .Select((s, i) => new { Draws = s, Index = i + 1 })
            .OrderByDescending(s => s.Draws.Key == active).ThenByDescending(s => s.Index);
        bool Matches(DrawResult d) => (day == null || d.CreatedAt.LocalDateTime.Date == day) &&
            (terms.Length == 0 || d.Kind == DrawKind.Numbers && parsed && d.Numbers.Contains(number) ||
             d.Kind != DrawKind.Numbers && (d.Items ?? []).Any(i =>
                 terms.All(t => $"{i.Group} {i.Label}".Contains(t, StringComparison.OrdinalIgnoreCase))));

        foreach (var session in sessions)
        {
            bool current = session.Draws.Key == active;
            string title = current ? "Текущая сессия" : $"Сессия {session.Index}";
            string time = session.Draws.OrderBy(d => d.DrawNumber).First().CreatedAt.LocalDateTime.ToString("dd.MM.yyyy  HH:mm:ss");
            foreach (var group in session.Draws.Where(d => d.Revealed).OrderBy(d => d.DrawNumber).GroupBy(d => d.Kind))
            {
                if (!group.Any(Matches)) continue;
                var draws = group.ToArray();
                bool teams = group.Key == DrawKind.Teams;
                int count = teams ? draws.Length : draws.Sum(d => d.Kind == DrawKind.Numbers ? d.Numbers.Count : d.Items?.Count ?? 0);
                string results = teams ? string.Join("\n", draws.Select(d => $"Тираж № {d.DrawNumber} · {ResultText(d)}")) :
                    string.Join("  ·  ", draws.Select(ResultText));
                rows.Add(new(session.Draws.Key, group.Key, current, title, time, draws, results,
                    teams ? CountLabel(count, "распределение", "распределения", "распределений") :
                        CountLabel(count, "результат", "результата", "результатов")));
            }
        }
        HistoryList.ItemsSource = rows;
        RefreshHistoryActions();
        Total.Text = CountLabel(rows.Count, "группа", "группы", "групп");
        EmptyHistory.Text = Period.SelectedIndex == 3 && !dateOk ? "Введите дату в формате ДД.ММ.ГГГГ" :
            history.Any(d => d.Revealed && !d.Rehearsal) ? "По этим параметрам ничего не найдено" : "Пока нет раскрытых результатов";
        EmptyHistory.Visibility = VisibleIf(rows.Count == 0);
        if (detailKey is { } key)
        {
            var group = rows.Find(g => g.SessionId == key.Session && g.Kind == key.Kind);
            if (group == null) CloseDetails();
            else ShowDetails(group);
        }
    }

    private void RefreshHistoryActions()
    {
        bool allow = !practice && !Frame.Blackout && (CanEdit || ShowingSummary);
        foreach (HistoryGroup group in HistoryList.Items)
            group.UpdateAction(group.Active && allow, group.Active && ShowingSummary && group.Kind == summaryKind);
        var activeSession = engine.Snapshot.SessionId;
        ClearButton.IsEnabled = CanEdit && !practice && history.Any(d => d.SessionId != activeSession);
        bool canReplay = CanEdit && !practice && !Frame.Blackout;
        if (detailKey != null && HistoryDetails.ItemsSource is HistoryDetail[] { Length: > 0 } details &&
            details[0].CanReplay != canReplay)
            HistoryDetails.ItemsSource = details.Select(d => new HistoryDetail(d.Draw, canReplay)).ToArray();
    }

    private void InspectRecord(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is HistoryGroup group) ShowDetails(group);
    }

    private void ShowDetails(HistoryGroup group)
    {
        detailKey = (group.SessionId, group.Kind);
        DetailTitle.Text = $"{group.Title} · {group.Session}";
        DetailTime.Text = group.Time;
        HistoryDetails.ItemsSource = group.Draws.Select(d => new HistoryDetail(d, CanEdit && !practice && !Frame.Blackout)).ToArray();
        DetailPanel.Visibility = Visibility.Visible;
        HistoryOverview.Visibility = Visibility.Collapsed;
    }

    private void BackToHistory(object sender, RoutedEventArgs e) => CloseDetails();

    private void CloseDetails()
    {
        detailKey = null;
        HistoryDetails.ItemsSource = null;
        DetailPanel.Visibility = Visibility.Collapsed;
        HistoryOverview.Visibility = Visibility.Visible;
    }

    private void RepeatRecord(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is HistoryDetail { CanReplay: true } row && !practice) Replay(row.Draw);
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
            CloseDetails();
            LoadHistory();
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
