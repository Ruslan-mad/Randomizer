using System.Windows;
using Randomizer.Core;
using Randomizer.Stage;

namespace Randomizer;

public partial class MainWindow
{
    private const int SummaryPageSize = 100;
    private int[] summaryNumbers = [];
    private int summaryPage;
    private Guid summarySession;
    private int SummaryPageCount => (summaryNumbers.Length + SummaryPageSize - 1) / SummaryPageSize;

    private void LoadSummary()
    {
        Guid active = engine.Snapshot.SessionId;
        if (summarySession != active) summaryPage = 0;
        summarySession = active;
        summaryNumbers = history.Where(d => d.SessionId == active && !d.Rehearsal && d.Revealed && d.Kind == DrawKind.Numbers)
            .OrderBy(d => d.DrawNumber).SelectMany(d => d.Numbers).ToArray();
        summaryPage = Math.Clamp(summaryPage, 0, Math.Max(0, SummaryPageCount - 1));
        RefreshSummaryControls();
    }

    private IEnumerable<int> SummarySlice() => summaryNumbers.Skip(summaryPage * SummaryPageSize).Take(SummaryPageSize);

    private void RefreshSummaryControls()
    {
        SummaryCount.Text = $"Числа текущей сессии · {summaryNumbers.Length}";
        SummaryNumbers.Text = summaryNumbers.Length == 0 ? "Пока нет раскрытых номеров" : string.Join("  ·  ", SummarySlice());
        SummaryPage.Text = LiveSummaryPage.Text = $"Страница {summaryPage + 1} из {SummaryPageCount}";
        HistorySummaryPager.Visibility = VisibleIf(SummaryPageCount > 1);
        LiveSummaryPager.Visibility = VisibleIf(Frame.SessionSummary && SummaryPageCount > 1);
        bool unlocked = !Frame.SessionSummary || !Frame.Blackout;
        SummaryPrev.IsEnabled = LiveSummaryPrev.IsEnabled = unlocked && summaryPage > 0;
        SummaryNext.IsEnabled = LiveSummaryNext.IsEnabled = unlocked && summaryPage + 1 < SummaryPageCount;
        ShowSummary.IsEnabled = CanEdit && !practice && !Frame.Blackout && summaryNumbers.Length > 0;
    }

    private void PageSummary(object sender, RoutedEventArgs e)
    {
        if (Frame.SessionSummary && Frame.Blackout) return;
        summaryPage = Math.Clamp(summaryPage + (sender == SummaryPrev || sender == LiveSummaryPrev ? -1 : 1),
            0, Math.Max(0, SummaryPageCount - 1));
        RefreshSummaryControls();
        if (Frame.SessionSummary) SetSummaryPage();
    }

    private void SetSummaryPage()
    {
        Frame.Numbers.Clear();
        foreach (var number in SummarySlice()) Frame.Numbers.Add(number);
        Frame.Count = Frame.Numbers.Count;
    }

    private void StartSummary(object sender, RoutedEventArgs e)
    {
        if (!CanEdit || practice || Frame.Blackout || summaryNumbers.Length == 0) return;
        state = Live.Replay;
        Frame.SessionSummary = true;
        Frame.Kind = DrawKind.Numbers.ToString();
        Frame.ShowIntro = false;
        Frame.Celebration = false;
        Frame.GridLayout = true;
        SetSummaryPage();
        Frame.Phase = ScenePhase.Winner;
        ShowPage(DrawTab);
        UpdateControls();
    }
}
