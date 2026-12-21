using System.Windows;
using Randomizer.Core;
using Randomizer.Stage;

namespace Randomizer;

public partial class MainWindow
{
    private const int NumericSummaryPageSize = 100;
    private const int TextSummaryPageSize = 8;
    private int[] summaryNumbers = [];
    private DrawResult[] summaryDraws = [];
    private SceneItem[] summaryItems = [];
    private DrawKind? summaryKind;
    private int summaryPage;
    private Guid summarySession;
    private bool loadingSummaryKinds;
    private bool summaryUserSelected;
    private bool summaryVisibilitySubscribed;
    private int SummaryPageCount => summaryKind switch
    {
        DrawKind.Numbers => (summaryNumbers.Length + NumericSummaryPageSize - 1) / NumericSummaryPageSize,
        DrawKind.Teams => summaryDraws.Length,
        _ => (summaryItems.Length + TextSummaryPageSize - 1) / TextSummaryPageSize
    };

    private sealed record SummaryKindOption(DrawKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    private void LoadSummary()
    {
        if (!summaryVisibilitySubscribed)
        {
            HistoryPage.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is false) summaryUserSelected = false;
            };
            summaryVisibilitySubscribed = true;
        }
        var previousKind = summaryKind;
        Guid active = engine.Snapshot.SessionId;
        if (summarySession != active)
        {
            summarySession = active;
            summaryKind = null;
            summaryPage = 0;
        }

        var winners = history
            .Where(d => d.SessionId == active && !d.Rehearsal && d.Revealed)
            .OrderBy(d => d.DrawNumber)
            .ToArray();
        var available = winners.Select(d => d.Kind).Distinct().ToHashSet();
        if (summaryKind is null || !available.Contains(summaryKind.Value) ||
            (!summaryUserSelected && !Frame.SessionSummary))
        {
            var activeKind = Kinds[Math.Clamp(KindBox.SelectedIndex, 0, Kinds.Length - 1)];
            summaryKind = available.Contains(activeKind) ? activeKind : winners.LastOrDefault()?.Kind;
        }
        if (summaryKind != previousKind) summaryPage = 0;

        loadingSummaryKinds = true;
        SummaryKindBox.ItemsSource = available
            .OrderBy(kind => winners.Last(d => d.Kind == kind).DrawNumber)
            .Select(kind => new SummaryKindOption(kind, SummaryLabel(kind)))
            .ToArray();
        SummaryKindBox.SelectedItem = SummaryKindBox.Items
            .Cast<SummaryKindOption>()
            .FirstOrDefault(option => option.Kind == summaryKind);
        loadingSummaryKinds = false;

        summaryDraws = summaryKind is { } kind
            ? winners.Where(d => d.Kind == kind).ToArray()
            : [];
        summaryNumbers = summaryKind == DrawKind.Numbers
            ? summaryDraws.SelectMany(d => d.Numbers).ToArray()
            : [];
        summaryItems = summaryKind is { } itemKind and not DrawKind.Numbers and not DrawKind.Teams
            ? summaryDraws.SelectMany(d => d.Items ?? Array.Empty<DrawItem>())
                .Select(i => new SceneItem(i.Label, ResolvePhoto(i.ImagePath), i.Group)).ToArray()
            : [];
        summaryPage = Math.Clamp(summaryPage, 0, Math.Max(0, SummaryPageCount - 1));
        RefreshSummaryControls();
    }

    private static string SummaryLabel(DrawKind kind) => kind switch
    {
        DrawKind.Numbers => "Числа",
        DrawKind.Names => "Имена",
        DrawKind.Photos => "Фото",
        DrawKind.Tickets => "Билеты",
        DrawKind.Weighted => "С весами",
        DrawKind.Prizes => "Призы",
        DrawKind.Teams => "Команды",
        _ => kind.ToString()
    };

    private IEnumerable<int> SummaryNumberSlice() =>
        summaryNumbers.Skip(summaryPage * NumericSummaryPageSize).Take(NumericSummaryPageSize);

    private IEnumerable<SceneItem> SummaryItemSlice() =>
        summaryItems.Skip(summaryPage * TextSummaryPageSize).Take(TextSummaryPageSize);

    private void RefreshSummaryControls()
    {
        string kindLabel = summaryKind is { } kind ? SummaryLabel(kind) : "";
        int total = summaryKind switch
        {
            DrawKind.Numbers => summaryNumbers.Length,
            DrawKind.Teams => summaryDraws.Length,
            _ => summaryItems.Length
        };
        SummaryCount.Text = summaryKind == DrawKind.Teams
            ? $"Команды · тиражей {total}"
            : string.IsNullOrEmpty(kindLabel) ? "Нет раскрытых итогов" : $"{kindLabel} · результатов {total}";
        SummaryNumbers.Text = FormatSummaryPage();
        int pageCount = SummaryPageCount;
        SummaryPage.Text = LiveSummaryPage.Text = pageCount == 0 ? "Страница 0 из 0" : $"Страница {summaryPage + 1} из {pageCount}";
        bool hasPages = pageCount > 1;
        HistorySummaryPager.Visibility = VisibleIf(hasPages);
        LiveSummaryPager.Visibility = VisibleIf(Frame.SessionSummary && hasPages);
        bool unlocked = !Frame.SessionSummary || !Frame.Blackout;
        SummaryPrev.IsEnabled = LiveSummaryPrev.IsEnabled = unlocked && summaryPage > 0;
        SummaryNext.IsEnabled = LiveSummaryNext.IsEnabled = unlocked && summaryPage + 1 < pageCount;
        ShowSummary.IsEnabled = CanEdit && !practice && !Frame.Blackout && summaryKind is not null && total > 0;
        SummaryKindBox.IsEnabled = !Frame.SessionSummary;
    }

    private string FormatSummaryPage()
    {
        if (summaryKind == DrawKind.Numbers)
            return summaryNumbers.Length == 0 ? "Пока нет раскрытых чисел" :
                string.Join("  ·  ", SummaryNumberSlice());
        if (summaryKind == DrawKind.Teams)
        {
            var draw = summaryDraws.ElementAtOrDefault(summaryPage);
            return draw?.Items is not { Count: > 0 } teams ? "Пока нет раскрытых команд" :
                string.Join(Environment.NewLine, teams.GroupBy(item => item.Group)
                    .Select(group => $"{group.Key} — {string.Join(", ", group.Select(item => item.Label))}"));
        }

        var items = SummaryItemSlice().ToArray();
        if (items.Length == 0) return "Пока нет раскрытых результатов";
        return string.Join("  ·  ", items.Select(item =>
            summaryKind == DrawKind.Prizes && !string.IsNullOrWhiteSpace(item.Group)
                ? $"{item.Label} — {item.Group}"
                : item.Label));
    }

    private void SummaryKindChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (loadingSummaryKinds || SummaryKindBox.SelectedItem is not SummaryKindOption selected) return;
        if (summaryKind == selected.Kind) return;
        summaryKind = selected.Kind;
        summaryUserSelected = true;
        summaryPage = 0;
        LoadSummary();
        if (Frame.SessionSummary) SetSummaryPage();
    }

    private void PageSummary(object sender, RoutedEventArgs e)
    {
        if (Frame.SessionSummary && Frame.Blackout) return;
        summaryPage = Math.Clamp(summaryPage +
            (sender == SummaryPrev || sender == LiveSummaryPrev ? -1 : 1),
            0, Math.Max(0, SummaryPageCount - 1));
        RefreshSummaryControls();
        if (Frame.SessionSummary) SetSummaryPage();
    }

    private void SetSummaryPage()
    {
        if (summaryKind == DrawKind.Numbers)
        {
            Frame.Numbers.Clear();
            foreach (var number in SummaryNumberSlice()) Frame.Numbers.Add(number);
            Frame.Results = [];
            Frame.Count = Frame.Numbers.Count;
        }
        else if (summaryKind == DrawKind.Teams)
        {
            Frame.Numbers.Clear();
            var draw = summaryDraws.ElementAtOrDefault(summaryPage);
            Frame.Results = draw?.Items?.Select(i => new SceneItem(i.Label, i.ImagePath, i.Group)).ToArray() ?? [];
            Frame.Count = Frame.Results.Count;
        }
        else
        {
            Frame.Numbers.Clear();
            Frame.Results = SummaryItemSlice().ToArray();
            Frame.Count = Frame.Results.Count;
        }
        Frame.Kind = summaryKind?.ToString() ?? DrawKind.Numbers.ToString();
    }

    private void StartSummary(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || practice || Frame.Blackout || summaryKind is null || SummaryPageCount == 0) return;
        state = Live.Replay;
        Frame.SessionSummary = true;
        Frame.ShowIntro = false;
        Frame.Celebration = false;
        Frame.GridLayout = true;
        SetSummaryPage();
        Frame.Phase = ScenePhase.Winner;
        ShowPage(DrawTab);
        UpdateControls();
    }
}
