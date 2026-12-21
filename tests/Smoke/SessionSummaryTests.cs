using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Randomizer.Core;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckSessionSummary(string root)
    {
        string data = Path.Combine(root, "SessionSummary");
        Guid active = Guid.NewGuid(), old = Guid.NewGuid();
        int[] first = Enumerable.Range(1, 100).ToArray();
        using (var store = new SqliteResultStore(data))
        {
            void Add(Guid session, int n, int[] numbers, bool reveal = true, DrawKind kind = DrawKind.Numbers, DrawItem[]? items = null)
            {
                var result = new DrawResult(Guid.NewGuid(), session, DateTimeOffset.UtcNow, numbers, false, "Перебор",
                    1, 999, DrawNumber: n, Kind: kind, Items: items);
                store.BeginAttempt(session, result.Id);
                store.Save(result);
                if (reveal) store.MarkRevealed(result.Id);
            }
            store.BeginSession(old);
            Add(old, 1, [991]);
            store.BeginSession(active);
            Add(active, 1, first);
            Add(active, 2, [992], false);
            Add(active, 3, [], kind: DrawKind.Teams, items: [new("Анна", Group: "Команда А"), new("Виктор", Group: "Команда Б")]);
            Add(active, 4, [], kind: DrawKind.Prizes, items: [new("Подарочный набор", Group: "Алиса")]);
            Add(active, 5, [], kind: DrawKind.Tickets, items: [new("0017")]);
            Add(active, 6, [6, 105]);
        }
        Open(data);
        Click("HistoryTab");
        var search = Field<TextBox>("Search");
        var list = Field<ListBox>("HistoryList");
        Check(Field<TextBlock>("SummaryCount").Text.EndsWith("102"), "Сводка включает только раскрытые числа текущей сессии.");
        foreach (var query in new[] { "Команда А Анна", "Алиса", "0017" })
        {
            search.Text = query;
            Check(list.Items.Count == (query == "0017" ? 2 : 1), "Поиск результата: " + query);
        }
        search.Text = "отсутствует";
        Check(list.Items.Count == 0 && Field<TextBlock>("SummaryCount").Text.EndsWith("102"), "Поиск не фильтрует итоги.");
        search.Clear();
        Capture("history-session-summary");
        Click("ShowSummary");
        Check(Frame.SessionSummary && Frame.Phase == ScenePhase.Winner && Frame.Numbers.SequenceEqual(first), "Первая страница содержит 100 чисел в порядке тиражей.");
        Click("LiveSummaryNext");
        Check(Frame.Numbers.SequenceEqual([6, 105]), "Следующая страница сохраняет повтор номера.");
        Capture("console-session-summary-page2");
        Click("LiveSummaryPrev");
        Check(Frame.Numbers.SequenceEqual(first), "Первая страница восстанавливается.");
        Click("StartButton");
        Check(!Frame.SessionSummary && Frame.Numbers.SequenceEqual([6, 105]), "Выход возвращает последний боевой тираж.");
        Click("BlackButton");
        Click("HistoryTab");
        Check(!Field<Button>("ShowSummary").IsEnabled, "Чёрный экран блокирует показ итогов.");
        Click("DrawTab");
        Click("BlackButton");
        Click("HistoryTab");
        window.Dispatcher.BeginInvoke(() =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().Single(w => w.Owner == window);
            dialog.DialogResult = true;
        }, DispatcherPriority.ApplicationIdle);
        Click("SessionButton");
        Click("HistoryTab");
        Check(list.Items.Count == 7 && !Field<Button>("ShowSummary").IsEnabled &&
            Field<TextBlock>("SummaryCount").Text.EndsWith(" 0"), "Новая сессия очищает сводку и сохраняет все предыдущие тиражи.");
        window.Close();
        Pump(80);
    }
}
