using System.Windows;
using Randomizer.Core;
using Randomizer.Stage;

namespace Randomizer;

public partial class MainWindow
{
    private int[] summaryNumbers = [];
    private DrawResult[] summaryDraws = [];
    private SceneItem[] summaryItems = [];
    private SummaryPageSlice[] summaryNumberPages = [];
    private SummaryPlan summaryPlan = new(1, []);
    private DrawKind? summaryKind;
    private int summaryPage;
    private bool ShowingSummary => state == Live.Replay && Frame.SessionSummary;
    private bool introBeforeSummary, gridBeforeSummary;
    private int countBeforeSummary;
    private int SummaryPageCount => summaryKind switch
    {
        DrawKind.Numbers => summaryNumberPages.Length,
        DrawKind.Teams => summaryDraws.Length,
        _ => summaryPlan.Pages.Count
    };

    private void LoadSummary(HistoryGroup group)
    {
        summaryKind = group.Kind;
        summaryPage = 0;
        summaryDraws = group.Draws;
        summaryNumbers = summaryKind == DrawKind.Numbers
            ? summaryDraws.SelectMany(d => d.Numbers).ToArray()
            : [];
        summaryItems = summaryKind is { } itemKind and not DrawKind.Numbers and not DrawKind.Teams
            ? summaryDraws.SelectMany(d => d.Items ?? Array.Empty<DrawItem>())
                .Select(i => new SceneItem(i.Label, ResolvePhoto(i.ImagePath), i.Group)).ToArray()
            : [];
        var textLayer = appearance.Design(StageScene.Draw).Layers
            .FirstOrDefault(layer => layer.Kind == "Number" && layer.Visible);
        var summaryArea = SummaryLayout.DisplayArea(textLayer);
        int digits = Math.Max(1, summaryNumbers.Select(number => number.ToString().Length).DefaultIfEmpty(1).Max());
        summaryNumberPages = summaryKind == DrawKind.Numbers
            ? SummaryLayout.BalancedPages(summaryNumbers.Length, SummaryLayout.NumberPageCapacity(digits, textLayer))
            : [];
        summaryPlan = summaryKind is { } layoutKind and not DrawKind.Numbers and not DrawKind.Teams
            ? SummaryLayout.Plan(summaryItems, summaryArea.Width, summaryArea.Height,
                layoutKind == DrawKind.Photos, Frame.ShowPhotoNames)
            : new(1, []);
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

    private IEnumerable<int> SummaryNumberSlice()
    {
        if (summaryPage >= summaryNumberPages.Length) return [];
        var page = summaryNumberPages[summaryPage];
        return summaryNumbers.Skip(page.Start).Take(page.Count);
    }

    private IEnumerable<SceneItem> SummaryItemSlice()
    {
        if (summaryPage >= summaryPlan.Pages.Count) return [];
        var page = summaryPlan.Pages[summaryPage];
        return summaryItems.Skip(page.Start).Take(page.Count);
    }

    private void RefreshSummaryControls()
    {
        int pageCount = SummaryPageCount;
        HistorySummaryPage.Text = LiveSummaryPage.Text = $"Страница {summaryPage + 1} из {pageCount}";
        HistorySummaryPager.Visibility = LiveSummaryPager.Visibility = VisibleIf(Frame.SessionSummary && pageCount > 1);
        HistorySummaryPrev.IsEnabled = LiveSummaryPrev.IsEnabled = !Frame.Blackout && summaryPage > 0;
        HistorySummaryNext.IsEnabled = LiveSummaryNext.IsEnabled = !Frame.Blackout && summaryPage + 1 < pageCount;
    }

    private void PageSummary(object sender, RoutedEventArgs e)
    {
        if (!ShowingSummary || Frame.Blackout || practice) return;
        summaryPage = Math.Clamp(summaryPage +
            (sender == LiveSummaryPrev || sender == HistorySummaryPrev ? -1 : 1),
            0, Math.Max(0, SummaryPageCount - 1));
        RefreshSummaryControls();
        if (Frame.SessionSummary) SetSummaryPage();
    }

    private void SetSummaryPage()
    {
        if (summaryKind == DrawKind.Numbers)
        {
            Frame.SummaryColumns = 0;
            Frame.Numbers.Clear();
            foreach (var number in SummaryNumberSlice()) Frame.Numbers.Add(number);
            Frame.Results = [];
            Frame.Count = Frame.Numbers.Count;
        }
        else if (summaryKind == DrawKind.Teams)
        {
            Frame.SummaryColumns = 0;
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
            Frame.SummaryColumns = summaryPlan.Columns;
        }
        Frame.Kind = summaryKind?.ToString() ?? DrawKind.Numbers.ToString();
    }

    private void StartSummary(object sender, RoutedEventArgs e)
    {
        if (practice || Frame.Blackout || (!CanEdit && !ShowingSummary) ||
            (sender as FrameworkElement)?.DataContext is not HistoryGroup group ||
            group.SessionId != engine.Snapshot.SessionId || !group.CanShow) return;
        if (ShowingSummary && summaryKind == group.Kind)
        {
            EndSummary();
            UpdateControls();
            return;
        }
        if (!ShowingSummary)
        {
            introBeforeSummary = Frame.ShowIntro;
            gridBeforeSummary = Frame.GridLayout;
            countBeforeSummary = Frame.Count;
        }
        LoadSummary(group);
        if (SummaryPageCount == 0) return;
        state = Live.Replay;
        Frame.SessionSummary = true;
        Frame.ShowIntro = false;
        Frame.Celebration = false;
        Frame.GridLayout = true;
        SetSummaryPage();
        Frame.Phase = ScenePhase.Winner;
        RefreshSummaryControls();
        UpdateControls();
    }

    private void EndSummary()
    {
        engine.EndReplay();
        RestoreWinner();
        Frame.ShowIntro = introBeforeSummary;
        Frame.Count = countBeforeSummary;
        Frame.GridLayout = gridBeforeSummary;
        Frame.SummaryColumns = 0;
        if (state == Live.Ready) Frame.Results = [];
    }
}
