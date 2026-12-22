using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randomizer.Core;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckSessionSummary(string root)
    {
        string data = Path.Combine(root, "SessionSummary");
        CheckSummaryLayouts();
        CheckHistoryExample(root);
        CreateSummaryPhoto(data);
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
            Add(active, 7, [], kind: DrawKind.Photos,
                items: Enumerable.Range(1, 30).Select(i => new DrawItem($"Фото {i:00}", "Photos/test.png")).ToArray());
            Add(active, 8, [], kind: DrawKind.Photos,
                items: Enumerable.Range(31, 20).Select(i => new DrawItem($"Фото {i:00}", "Photos/test.png")).ToArray());
            string[] surnames = ["Преображенская", "Александровская", "Кузнецова-Петровская"];
            Add(active, 9, [], kind: DrawKind.Names,
                items: Enumerable.Range(1, 37).Select(i => new DrawItem($"{surnames[i % surnames.Length]} Мария {i:000}")).ToArray());
            Add(active, 10, [], kind: DrawKind.Names, items: [new("Анна"), new("Анна")]);
            Add(active, 11, [], kind: DrawKind.Teams, items: [new("Анна", Group: "Красные"), new("Виктор", Group: "Синие")]);
            Add(active, 12, [], kind: DrawKind.Weighted, items: [new("Редкий предмет")]);
        }
        Open(data);
        Click("HistoryTab");
        var search = Field<TextBox>("Search");
        var list = Field<ListBox>("HistoryList");
        object Group(string title, bool activeGroup = true) => list.Items.Cast<object>().Single(item =>
            Equals(item.GetType().GetProperty("Title")!.GetValue(item), title) &&
            Equals(item.GetType().GetProperty("Active")!.GetValue(item), activeGroup));
        string Cell(object row, string property) => (string)row.GetType().GetProperty(property)!.GetValue(row)!;
        Button RowButton(ListBox view, object row, string caption)
        {
            view.ScrollIntoView(row);
            view.UpdateLayout();
            var container = (ListBoxItem)view.ItemContainerGenerator.ContainerFromItem(row);
            return Descendants<Button>(container).Single(b => Equals(b.Content, caption));
        }
        void Show(string kind) => Click(RowButton(list, Group(kind), "Показать итоги"));
        void OpenHistory() => Click("HistoryTab");
        var nums = Group("Числа");
        string numbersText = Cell(nums, "Results");
        Check(list.Items.Count == 8 && Cell(nums, "Count") == "102 результата" &&
            numbersText.EndsWith("100  ·  6  ·  105") && !numbersText.Contains("992") &&
            Cell(Group("Числа", false), "Results") == "991", "История группирует по виду и сессии, сохраняет повторы и скрывает нераскрытое.");
        search.Text = "105";
        Check(list.Items.Count == 1 && Cell(Group("Числа"), "Results") == numbersText, "Поиск оставляет всю строку чисел.");
        foreach (var query in new[] { "Команда А Анна", "Алиса", "0017" })
        {
            search.Text = query;
            Check(list.Items.Count == (query == "0017" ? 2 : 1), "Поиск результата: " + query);
        }
        search.Text = "отсутствует";
        Check(list.Items.Count == 0, "Поиск не показывает посторонних групп.");
        search.Clear();
        Check(Cell(Group("Имена"), "Results").EndsWith("Анна  ·  Анна") && Cell(Group("Команды"), "Results").Contains("Тираж № 11"),
            "Повторяющиеся имена и отдельные распределения команд различимы.");
        Capture("history-session-summary");
        Frame.ShowIntro = true;
        search.Text = "Анна";
        var sameButton = RowButton(list, Group("Имена"), "Показать итоги");
        var listBefore = list.ItemsSource;
        var scroll = Descendants<ScrollViewer>(list).First();
        double offset = scroll.VerticalOffset;
        Point position = sameButton.TranslatePoint(new Point(), window);
        Click(sameButton);
        Check(list.IsVisible && Equals(sameButton.Content, "Скрыть итоги") && !Frame.ShowIntro &&
            list.ItemsSource == listBefore && scroll.VerticalOffset == offset && search.Text == "Анна" &&
            (sameButton.TranslatePoint(new Point(), window) - position).Length < .5,
            "Та же кнопка меняет подпись, фильтр и позиция истории сохраняются.");
        Check(Frame.SessionSummary && Frame.Kind == DrawKind.Names.ToString() &&
            Frame.Results.Count == 39 && Frame.Results[0].Label.EndsWith("001") && Frame.SummaryColumns > 0,
            "Итоги показывают обе жеребьёвки имён в порядке тиражей.");
        var preview = (SceneControl)Field<ContentControl>("PreviewHost").Content;
        var summaryTitle = preview.Controller.Design(StageScene.Summary).Layers.Single(layer => layer.Kind == "Text");
        Check(summaryTitle.Text == "ИТОГИ СЕССИИ", "Сцена итогов имеет свой заголовок.");
        Save(Render(new SceneControl(preview.Controller), 1920, 1080), "summary-names-39-1080p");
        Click(sameButton);
        Check(!Frame.SessionSummary && Frame.ShowIntro && list.ItemsSource == listBefore && Equals(sameButton.Content, "Показать итоги") &&
            Frame.Kind == DrawKind.Weighted.ToString() && Frame.Results.Single().Label == "Редкий предмет" && !Frame.Celebration &&
            (sameButton.TranslatePoint(new Point(), window) - position).Length < .5,
            "Скрытие той же кнопкой вернуло заставку поверх предыдущего победителя.");
        Frame.ShowIntro = false;
        search.Clear();
        OpenHistory();
        var photosButton = RowButton(list, Group("Фото"), "Показать итоги");
        var photosPosition = photosButton.TranslatePoint(new Point(), window);
        Click(photosButton);
        Check((photosButton.TranslatePoint(new Point(), window) - photosPosition).Length < .5,
            "При появлении навигации сводки кнопка остаётся на прежнем месте.");
        Check(Frame.Kind == DrawKind.Photos.ToString() && Frame.Results.Count == 25 &&
            Frame.Results.All(item => item.ImagePath != null) && Frame.ShowPhotoNames, "Обе фотожеребьёвки составляют одну сводку.");
        Capture("history-active-photo-summary");
        Click("DrawTab");
        Capture("console-photo-session-summary");
        Click("LiveSummaryNext");
        Check(Frame.Results.Count == 25 && Frame.Results[0].Label == "Фото 26", "Навигация по фото показывает вторую страницу.");
        OpenHistory();
        Click("HistorySummaryPrev");
        Check(Frame.Results[0].Label == "Фото 01", "Навигация по фото возвращает первую страницу.");
        var listBeforeSwitch = list.ItemsSource;
        Show("Билеты");
        Check(Frame.SessionSummary && listBeforeSwitch == list.ItemsSource &&
            Equals(RowButton(list, Group("Фото"), "Показать итоги").Content, "Показать итоги"),
            "Смена группы в истории сохраняет показ и переключает активную кнопку.");
        Check(Frame.Results.Single().Label == "0017", "Билеты сохраняют ведущие нули.");
        Show("Команды");
        Check(Frame.Results.Count == 2 && Frame.Results[0].Group == "Команда А", "Первая страница команд сохраняет первый состав.");
        Click("HistorySummaryNext");
        Check(Frame.Results[0].Group == "Красные", "Вторая страница команд сохраняет следующее распределение.");
        Show("Призы");
        Check(Frame.Results.Single().Group == "Алиса", "Итоги приза сохраняют получателя.");
        Show("С весами");
        Check(Frame.Results.Single().Label == "Редкий предмет", "Старый взвешенный режим поддерживает итоги.");
        Show("Числа");
        Check(Frame.SessionSummary && Frame.Phase == ScenePhase.Winner &&
            Frame.Numbers.SequenceEqual(first.Concat([6, 105])),
            "Сто два коротких числа показаны на одной странице без одинокого хвоста.");
        Click("DrawTab");
        Capture("console-session-summary-numbers-102");
        Click("StartButton");
        Check(!Frame.SessionSummary && Frame.Kind == DrawKind.Weighted.ToString() &&
            Frame.Results.Single().Label == "Редкий предмет", "Выход возвращает последнего боевого победителя.");
        Click("HistoryTab");
        Click(RowButton(list, Group("Числа"), "Подробнее"));
        var details = Field<ListBox>("HistoryDetails");
        Capture("history-detail-numbers");
        Click(Descendants<Button>(Field<Grid>("DetailPanel")).Single(b => Equals(b.Content, "‹  К истории")));
        Check(list.IsVisible && list.Items.Count == 8 && Cell(Group("Числа"), "Count") == "102 результата" &&
            details.Items.Count == 0, "Возврат к истории закрывает подробности и сохраняет актуальные группы.");
        Click(RowButton(list, Group("Числа"), "Подробнее"));
        Check(details.Items.Count == 2, "Подробности содержат только два раскрытых тиража чисел.");
        Click(RowButton(details, details.Items[0], "Повторить тираж"));
        Check(!Frame.SessionSummary && Frame.Numbers.SequenceEqual(first), "Оператор повторил первый выбранный тираж.");
        Pump(300); Click("StartButton");
        OpenHistory();
        Click(RowButton(list, Group("Числа"), "Подробнее"));
        Click(RowButton(details, details.Items[1], "Повторить тираж"));
        Check(Frame.Numbers.SequenceEqual([6, 105]), "Оператор повторил второй выбранный тираж.");
        Pump(300); Click("StartButton");
        Click("BlackButton");
        Click("HistoryTab");
        Check(!RowButton(list, Group("Числа"), "Показать итоги").IsEnabled, "Чёрный экран блокирует показ итогов.");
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
        Check(list.Items.Count == 8 && list.Items.Cast<object>().All(row => Equals(row.GetType().GetProperty("Active")!.GetValue(row), false)),
            "Новая сессия сохраняет прежние группы, показ сводок доступен только в текущей.");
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
        Show("Имена");
        Check(Frame.SessionSummary && Frame.Kind == DrawKind.Names.ToString() &&
            Frame.Results.Single().Label == winner && Frame.Count == 1 && Frame.Numbers.Count == 0,
            "Сессия без чисел сразу выводит единственный текстовый результат.");
        Click("DrawTab");
        Capture("console-text-only-session-summary");
        Pump(120);
        Click("StartButton");
        Check(!Frame.SessionSummary && Frame.Kind == DrawKind.Names.ToString() &&
            Frame.Results.Single().Label == winner,
            "Выход из текстовой сводки возвращает того же победителя.");
        window.Close();
        Pump(80);
    }

    private static void CheckHistoryExample(string root)
    {
        string data = Path.Combine(root, "HistoryExample");
        Guid session = Guid.NewGuid();
        var now = DateTimeOffset.Now.Date.AddHours(18);
        using (var store = new SqliteResultStore(data))
        {
            store.BeginSession(session);
            void Add(int draw, DrawKind kind, int[] numbers, params DrawItem[] items)
            {
                var result = new DrawResult(Guid.NewGuid(), session, now.AddMinutes(draw), numbers, false, "Магнит",
                    1, 150, DrawNumber: draw, Kind: kind, Items: items);
                store.BeginAttempt(session, result.Id);
                store.Save(result);
                store.MarkRevealed(result.Id);
            }
            int[][] numbers = [[7], [42, 136], [18], [63], [7, 81, 23], [105], [52], [34, 96]];
            for (int i = 0; i < numbers.Length; i++) Add(i + 1, DrawKind.Numbers, numbers[i]);
            Add(9, DrawKind.Names, [], new DrawItem("Анна Миронова"), new DrawItem("Олег Мартынов"), new DrawItem("Мария Ким"));
            Add(10, DrawKind.Photos, [], new DrawItem("Алина"), new DrawItem("Дмитрий"));
            Add(11, DrawKind.Tickets, [], new DrawItem("А-0007"), new DrawItem("Б-0152"));
            Add(12, DrawKind.Teams, [], new DrawItem("Ирина", Group: "Север"), new DrawItem("Антон", Group: "Север"),
                new DrawItem("Егор", Group: "Юг"), new DrawItem("Марина", Group: "Юг"));
        }
        Open(data);
        Click("HistoryTab");
        var list = Field<ListBox>("HistoryList");
        Check(list.Items.Count == 5, "Двенадцать тиражей пяти видов занимают пять строк.");
        Capture("history-12-draws-five-groups");
        window.Close();
        Pump(80);
    }

    private static void CheckSummaryLayouts()
    {
        var short9 = Enumerable.Range(1, 9).Select(i => new SceneItem($"Имя {i}")).ToArray();
        var names39 = Enumerable.Range(1, 39).Select(i => new SceneItem($"Имя {i:00}")).ToArray();
        var standardNumberLayer = SceneDesign.BuiltIn(StageScene.Summary, SceneTheme.Premium)
            .Layers.Single(layer => layer.Kind == "Number");
        Check(SummaryLayout.DisplayArea(standardNumberLayer) == SummaryLayout.DisplayArea(null),
            "Стандартная сцена итогов использует общую расчётную область.");
        var onePage102 = SummaryLayout.BalancedPages(102, SummaryLayout.NumberPageCapacity(3, standardNumberLayer));
        var tickets600 = SummaryLayout.Plan(Enumerable.Range(1, 600)
            .Select(_ => new SceneItem("1")).ToArray(), 1830, 681);
        var longLabels = SummaryLayout.Plan(Enumerable.Range(1, 600)
            .Select(i => new SceneItem($"Длинная фамилия участника номер {i:000} с продолжением")).ToArray(), 1830, 681);
        var photos30 = SummaryLayout.Plan(Enumerable.Range(1, 30)
            .Select(i => new SceneItem($"Фото {i:00}", "photo.png")).ToArray(), 1830, 681, true);
        var photos40 = SummaryLayout.Plan(Enumerable.Range(1, 40)
            .Select(i => new SceneItem($"Фото {i:00}", "photo.png")).ToArray(), 1830, 681, true);

        Check(SummaryLayout.Plan(short9, 1830, 681).Pages.Count == 1 &&
            SummaryLayout.Plan(names39, 1830, 681).Pages.Count == 1,
            "Девять и тридцать девять коротких имён помещаются на одной странице.");
        Check(onePage102.Length == 1 && onePage102[0].Count == 102,
            "Короткие числа используют общий расчёт страниц без одинокого хвоста.");
        Check(tickets600.Pages.Count == 6 && tickets600.Pages.All(page => page.Count == 100),
            "Шестьсот коротких билетов ограничены ста результатами на странице.");
        Check(longLabels.Pages.Count > 1 &&
            longLabels.Pages.Max(page => page.Count) - longLabels.Pages.Min(page => page.Count) <= 1,
            "Длинные списки делятся на равные страницы.");
        Check(photos30.Pages.Count == 1 && photos30.Pages[0].Count == 30 &&
            photos40.Pages.Count == 2 && photos40.Pages.Select(page => page.Count).Order().SequenceEqual([20, 20]),
            "Сетка фото помещает до тридцати фото на экран и делит сорок поровну.");
    }

    private static void CreateSummaryPhoto(string data)
    {
        string folder = Path.Combine(data, "Photos");
        Directory.CreateDirectory(folder);
        byte[] pixels = new byte[64 * 48 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 190;
            pixels[i + 1] = 90;
            pixels[i + 2] = 40;
            pixels[i + 3] = 255;
        }
        var bitmap = BitmapSource.Create(64, 48, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(folder, "test.png"));
        encoder.Save(output);
    }
}
