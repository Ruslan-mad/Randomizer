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
            Add(active, 7, [], kind: DrawKind.Names,
                items: Enumerable.Range(1, 9).Select(i => new DrawItem($"Имя {i}")).ToArray());
            Add(active, 8, [], kind: DrawKind.Weighted, items: [new("Редкий предмет")]);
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
        var kinds = Field<ComboBox>("SummaryKindBox");
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        Pump(120);
        Check(kinds.SelectedItem?.ToString() == "Имена", "Смена вида на пульте переключает неявный выбор сводки.");
        Field<ComboBox>("KindBox").SelectedIndex = 0;
        Pump(120);
        Check(kinds.SelectedItem?.ToString() == "Числа", "Смена режима пульта возвращает числовую сводку.");
        kinds.SelectedItem = kinds.Items.Cast<object>().Single(x => x.ToString() == "Имена");
        Check(Field<TextBlock>("SummaryCount").Text.EndsWith("9") &&
            Field<TextBlock>("SummaryPage").Text.EndsWith("2"), "Текстовая сводка показывает все имена страницами по восемь.");
        Click("ShowSummary");
        Check(Frame.SessionSummary && Frame.Kind == DrawKind.Names.ToString() &&
            Frame.Results.Count == 8 && Frame.Results[0].Label == "Имя 1",
            "Текстовые итоги переданы сцене с восемью результатами первой страницы.");
        Capture("console-text-session-summary");
        Click("LiveSummaryNext");
        Check(Frame.Results.Count == 1 && Frame.Results[0].Label == "Имя 9",
            "Вторая страница текстовой сводки показывает оставшееся имя.");
        Click("HistoryTab");
        Check(kinds.SelectedItem?.ToString() == "Имена", "Возврат в историю не сбрасывает выбранный вид итогов.");
        search.Text = "отсутствует";
        Check(Frame.Kind == DrawKind.Names.ToString(), "Фильтр истории не меняет вид открытой сводки.");
        search.Clear();
        Click("DrawTab");
        Click("StartButton");
        Check(!Frame.SessionSummary && Frame.Kind == DrawKind.Weighted.ToString() &&
            Frame.Results.Single().Label == "Редкий предмет",
            "Выход из текстовых итогов возвращает последнего победителя.");
        Click("HistoryTab");
        kinds.SelectedItem = kinds.Items.Cast<object>().Single(x => x.ToString() == "Билеты");
        Click("ShowSummary");
        Check(Frame.Kind == DrawKind.Tickets.ToString() && Frame.Results.Single().Label == "0017",
            "Билетовые итоги переданы без потери нулей.");
        Click("StartButton");
        Click("HistoryTab");
        kinds.SelectedItem = kinds.Items.Cast<object>().Single(x => x.ToString() == "Команды");
        Click("ShowSummary");
        Check(Frame.Kind == DrawKind.Teams.ToString() && Frame.Results.Count == 2 &&
            Frame.Results.Any(i => i.Group == "Команда А"), "Командные итоги показывают участников одного тиража.");
        Click("StartButton");
        Click("HistoryTab");
        kinds.SelectedItem = kinds.Items.Cast<object>().Single(x => x.ToString() == "Призы");
        Click("ShowSummary");
        Check(Frame.Kind == DrawKind.Prizes.ToString() && Frame.Results.Single().Group == "Алиса",
            "Итоги приза сохраняют получателя.");
        Click("StartButton");
        Click("HistoryTab");
        kinds.SelectedItem = kinds.Items.Cast<object>().Single(x => x.ToString() == "С весами");
        Click("ShowSummary");
        Check(Frame.Kind == DrawKind.Weighted.ToString() && Frame.Results.Single().Label == "Редкий предмет",
            "Взвешенные итоги переданы сцене.");
        Click("StartButton");
        Click("HistoryTab");
        Capture("history-session-summary");
        kinds.SelectedItem = kinds.Items.Cast<object>().Single(x => x.ToString() == "Числа");
        Click("ShowSummary");
        Check(Frame.SessionSummary && Frame.Phase == ScenePhase.Winner && Frame.Numbers.SequenceEqual(first), "Первая страница содержит 100 чисел в порядке тиражей.");
        Click("LiveSummaryNext");
        Check(Frame.Numbers.SequenceEqual([6, 105]), "Следующая страница сохраняет повтор номера.");
        Capture("console-session-summary-page2");
        Click("LiveSummaryPrev");
        Check(Frame.Numbers.SequenceEqual(first), "Первая страница восстанавливается.");
        Click("StartButton");
        Check(!Frame.SessionSummary && Frame.Kind == DrawKind.Weighted.ToString() &&
            Frame.Results.Single().Label == "Редкий предмет", "Выход возвращает последнего боевого победителя.");
        Click("HistoryTab");
        Click("RepeatSelection");
        Check(!Frame.SessionSummary && Frame.Kind == DrawKind.Weighted.ToString() &&
            Frame.Results.Single().Label == "Редкий предмет", "Повтор выбранного текстового тиража остаётся отдельным от итогов.");
        Click("StartButton");
        Check(Frame.Kind == DrawKind.Weighted.ToString() && Frame.Results.Single().Label == "Редкий предмет",
            "Завершение повтора возвращает последнего боевого победителя.");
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
        Check(list.Items.Count == 9 && !Field<Button>("ShowSummary").IsEnabled &&
            Field<TextBlock>("SummaryCount").Text == "Нет раскрытых итогов",
            "Новая сессия очищает сводку и сохраняет все предыдущие тиражи.");
        Click("DrawTab");
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        Field<TextBox>("EntriesInput").Text = "Единственное имя\nВторое имя\nТретье имя";
        Field<CheckBox>("UseCountdown").IsChecked = false;
        Field<ComboBox>("ModeBox").SelectedIndex = 1;
        Pump(120);
        Click("StartButton");
        Check(Frame.Phase == ScenePhase.Running && Frame.Kind == DrawKind.Names.ToString(),
            "После новой сессии стартует текстовый тираж без числового пула.");
        Pump(120);
        Click("StartButton");
        Until(() => Frame.Phase == ScenePhase.Winner,
            $"Текстовый тираж завершился. Phase={Frame.Phase}; problem={Field<TextBlock>("Problem").Text}");
        Until(() => Field<Button>("ReplayLast").IsEnabled, "Кнопка повтора доступна после текстового тиража.");
        string[] candidates = ["Единственное имя", "Второе имя", "Третье имя"];
        string winner = Frame.Results.Single().Label;
        Check(candidates.Contains(winner), "Победитель входит в заданный список имён.");
        Click("HistoryTab");
        var textKinds = Field<ComboBox>("SummaryKindBox");
        Check(textKinds.SelectedItem?.ToString() == "Имена", "В сессии только с текстовым результатом сводка сразу выбирает этот вид.");
        Click("ShowSummary");
        Check(Frame.SessionSummary && Frame.Kind == DrawKind.Names.ToString() &&
            Frame.Results.Single().Label == winner && Frame.Count == 1 && Frame.Numbers.Count == 0,
            "Сессия без чисел сразу выводит единственный текстовый результат.");
        Capture("console-text-only-session-summary");
        Pump(120);
        Click("StartButton");
        Check(!Frame.SessionSummary && Frame.Kind == DrawKind.Names.ToString() &&
            Frame.Results.Single().Label == winner,
            "Выход из текстовой сводки возвращает того же победителя.");
        window.Close();
        Pump(80);
    }
}
