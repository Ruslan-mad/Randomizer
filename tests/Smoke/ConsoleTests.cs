using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Randomizer;
using Randomizer.Core;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckLegacyWeightedSettings(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), "{\"KindIndex\":7,\"Count\":4,\"From\":12,\"To\":88,\"Animation\":\"Барабаны\"}");
        Open(folder);
        Check(Field<ComboBox>("KindBox").SelectedIndex == 1 && Field<NumberField>("CountBox").Value == 4 &&
            Field<NumberField>("FromBox").Value == 12 && Field<NumberField>("ToBox").Value == 88,
            "Старая настройка взвешенного режима безопасно открывается как числа и сохраняет остальные параметры.");
        Check(Field<Slider>("TextSpeedSlider").Value == 5, "Старый файл настроек получает скорость текста по умолчанию 5/с.");
        window.Close(); Pump(100);
    }

    private static void CheckModeConsole()
    {
        Click("DrawTab");
        Click("RehearsalBox");
        Field<CheckBox>("UseCountdown").IsChecked = false;
        Field<ComboBox>("ModeBox").SelectedIndex = 1;
        var kinds = new (int Index, string Input, int ResultCount)[]
        {
            (2, "Алиса\nБорис", 1), (4, "Билет-0007\nAB-009", 1),
            (5, "Алиса\nБорис\nВера\nГлеб", 4), (6, "Книга\nСертификат", 1)
        };
        foreach (var item in kinds)
        {
            Field<ComboBox>("KindBox").SelectedIndex = item.Index;
            Field<TextBox>("EntriesInput").Text = item.Input;
            if (item.Index == 6) Field<TextBox>("ParticipantInput").Text = "Алиса";
            if (item.Index == 2)
            {
                Check(Field<Slider>("TextSpeedSlider").IsVisible && Field<TextBlock>("TextSpeedValue").Text == "5/с",
                    "Ползунок скорости виден только для текста и начинается с 5/с.");
                Field<Slider>("TextSpeedSlider").Value = 9;
                Field<ComboBox>("AnimationBox").SelectedItem = "Магнит";
                Capture("mode-names");
            }
            if (item.Index == 5) Capture("mode-teams");
            Pump(120);
            Check(Field<CheckBox>("NoRepeatsBox").IsVisible == (item.Index != 5), $"Видимость фильтра исключений соответствует режиму {item.Index}.");
            Click("StartButton");
            Check(Frame.Phase == ScenePhase.Running && Frame.Candidates.Count > 0, $"Режим {item.Index} показывает список и запускается. Phase={Frame.Phase}; проблема={Field<TextBlock>("Problem").Text}");
            if (item.Index == 2) Check(Frame.TextSpeed == 9, "Скорость из пульта передана сцене.");
            Pump(120);
            Click("StartButton");
            Until(() => Frame.Phase == ScenePhase.Winner, $"Режим {item.Index} завершил показ.");
            Until(() => Field<Button>("ReplayLast").IsEnabled, $"Режим {item.Index} подтвердил показ.");
            Check(Frame.Results.Count == item.ResultCount, $"Режим {item.Index} показал ожидаемое число результатов.");
            if (item.Index == 2)
            {
                var winner = Frame.Results.ToArray();
                Field<Slider>("TextSpeedSlider").Value = 12;
                Check(Frame.Results.SequenceEqual(winner), "Смена скорости не меняет уже показанного победителя.");
                Field<Slider>("TextSpeedSlider").Value = 9;
            }
            Pump(260);
            if (item.Index == 4) Check(Frame.Results[0].Label is "Билет-0007" or "AB-009", "Билет сохранён как текст с префиксом и нулями.");
            if (item.Index == 5) Check(Frame.Results.Select(x => x.Group).Distinct().Count() == 2, "Команды содержат всех участников и группы.");
            if (item.Index == 5)
            {
                var fields = Descendants<TextBox>(Field<StackPanel>("TeamNamesPanel")).ToArray();
                fields[0].Text = "Синие"; fields[1].Text = "Красные";
                Check(Frame.Results.All(x => x.Group is "Команда 1" or "Команда 2"), "Ввод названий не меняет уже показанное распределение.");
                Click("RenameTeamsButton");
                Check(Frame.Results.Select(x => x.Group).Distinct().Order().SequenceEqual(new[] { "Красные", "Синие" }),
                    "Кнопка применяет названия к текущему победившему тиражу без новой жеребьёвки.");
            }
            if (item.Index == 6) Check(Frame.Results[0].Group == "Алиса", "Приз привязан к получателю.");
        }
        Click("RehearsalBox");
        Check(Field<ComboBox>("KindBox").SelectedIndex == 1 && Field<NumberField>("CountBox").Value == 3,
            "После репетиции восстановлены боевой режим и число результатов.");
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        Field<Slider>("TextSpeedSlider").Value = 9;
        Pump(350);
        Field<ComboBox>("KindBox").SelectedIndex = 5;
        var savedTeamFields = Descendants<TextBox>(Field<StackPanel>("TeamNamesPanel")).ToArray();
        savedTeamFields[0].Text = "Оранжевые"; savedTeamFields[1].Text = "Фиолетовые";
        Pump(350);
        Field<ComboBox>("KindBox").SelectedIndex = 1;
        Pump(350);
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        Field<ComboBox>("KindBox").SelectedIndex = 1;
        Field<ComboBox>("AnimationBox").SelectedItem = DrawAnimations.Numeric[0];
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        foreach (var animation in DrawAnimations.Text)
        {
            Field<ComboBox>("AnimationBox").SelectedItem = animation;
            Field<ComboBox>("KindBox").SelectedIndex = 1;
            Check(Field<ComboBox>("AnimationBox").SelectedItem as string == DrawAnimations.Numeric[0] &&
                !Field<DockPanel>("TextSpeedOptions").IsVisible,
                $"Текстовый эффект «{animation}» не меняет числовую настройку и скрывает скорость в числах.");
            Field<ComboBox>("KindBox").SelectedIndex = 2;
            Check(Field<ComboBox>("AnimationBox").SelectedItem as string == animation &&
                Field<DockPanel>("TextSpeedOptions").IsVisible,
                $"Эффект «{animation}» восстановлен после переключения режима.");
        }
        Field<ComboBox>("AnimationBox").SelectedItem = "Волна";
        Pump(350);
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        Field<TextBox>("EntriesInput").Text = "Имя для очистки";
        Pump(350);
        Field<TextBox>("EntriesInput").Text = "";
        Pump(350);
        Field<ComboBox>("KindBox").SelectedIndex = 1;
        Field<ComboBox>("KindBox").SelectedIndex = 2;
        Check(Field<TextBox>("EntriesInput").Text.Length == 0 && !Field<Button>("StartButton").IsEnabled,
            "Пустой список имён сохранён после переключения; запуск без списка заблокирован.");
        Capture("mode-empty-list");
    }

    private static async Task CheckPhotoRestart(string folder)
    {
        var image = new RenderTargetBitmap(12, 12, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) context.DrawRectangle(Brushes.CornflowerBlue, null, new System.Windows.Rect(0, 0, 12, 12));
        image.Render(visual);
        var source = Path.Combine(Path.GetDirectoryName(folder)!, "Синтетическое фото.png");
        using (var stream = File.Create(source)) { var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); encoder.Save(stream); }
        var broken = Path.Combine(Path.GetDirectoryName(folder)!, "Испорченный файл.jpg");
        File.WriteAllText(broken, "not an image");
        Open(folder);
        Field<ComboBox>("KindBox").SelectedIndex = 3;
        var import = typeof(MainWindow).GetMethod("ImportPhotoFiles", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Не найден импорт фото.");
        var importing = (Task)import.Invoke(window, [new[] { source, source, broken }])!;
        Check(!Field<Button>("StartButton").IsEnabled, "Старт заблокирован на время смешанного импорта фото.");
        await importing;
        Check(Field<ListBox>("PhotoList").Items.Count == 1 && Field<Button>("StartButton").IsEnabled,
            "Дубликат и битый файл пропущены; валидное фото готово к запуску.");
        Check(Field<TextBlock>("NoticeText").Text.Contains("Пропущено", StringComparison.Ordinal), "Пульт сообщил о пропущенных файлах.");
        Capture("mode-photos");
        Field<ComboBox>("ModeBox").SelectedIndex = 1;
        Field<CheckBox>("UseCountdown").IsChecked = false;
        Field<CheckBox>("ShowPhotoNamesBox").IsChecked = false;
        Check(!Frame.ShowPhotoNames, "Подписи фото отключены в настройке пульта.");
        Click("StartButton"); Pump(120); Click("StartButton");
        Until(() => Field<Button>("ReplayLast").IsEnabled, "Фото показано на сцене.");
        Check(Frame.Results.Single().ImagePath is { } p && File.Exists(p), "Победившее фото имеет абсолютный локальный путь.");
        window.Close(); Pump(100);
        var copy = folder + "-copy";
        CopyData(folder, copy);
        Open(copy);
        Check(Frame.Results.Single().ImagePath is { } restored && restored.StartsWith(Path.Combine(copy, "Photos"), StringComparison.OrdinalIgnoreCase) && File.Exists(restored),
            "После перемещения Data фото восстановилось из относительного пути.");
        Check(!Frame.ShowPhotoNames && Field<CheckBox>("ShowPhotoNamesBox").IsChecked == false,
            "После переноса Data сохранено отключение подписей фото.");
        Field<ListBox>("PhotoList").SelectedIndex = 0;
        Click("RemovePhoto"); Pump(350);
        Field<ComboBox>("KindBox").SelectedIndex = 1;
        Field<ComboBox>("KindBox").SelectedIndex = 3;
        Check(Field<ListBox>("PhotoList").Items.Count == 0 && !Field<Button>("StartButton").IsEnabled,
            "Удалённое последнее фото осталось удалённым после повторного входа; запуск заблокирован.");
        window.Close(); Pump(100);
    }

    private static int[] CheckConsole(string? videoPath)
    {
        Check(Frame.Phase == ScenePhase.Ready && Frame.Numbers.Count == 0, "Пульт готов без победителя.");
        Capture("01-console");
        Click("SettingsButton");
        Check(Field<StackPanel>("GeneralSection").IsVisible, "Настройки экрана открываются.");
        Capture("09-settings");
        Click("SoundTab");
        var sound = Field<ContentControl>("SoundSection");
        var levels = Descendants<Slider>(sound).ToArray();
        Check(levels.Length == 5 && Descendants<CheckBox>(sound).Count() == 5, "Доступны общий уровень и четыре канала.");
        Capture("10-sound");
        levels[0].Value = 0;
        Click(Descendants<Button>(sound).Single(button => button.Name == "ListenAll"));
        Click("KeysTab");
        Capture("keys");
        Click("DataTab");
        Capture("data");
        Click("DrawTab");
        Check(Field<Slider>("VolumeSlider").Value == 0 && Frame.Phase == ScenePhase.Ready,
            "Прослушивание не запускает розыгрыш. Общая громкость синхронизирована.");
        Click("Speaker");
        Click("EditorTab");
        Check(Field<ContentControl>("EditorPage").Content is AppearanceEditorControl, "Открыт редактор.");
        Capture("07-editor");
        CheckEditor(videoPath);
        Click("DrawTab");
        Click("BlackButton");
        Check(Frame.Blackout && !Field<Button>("StartButton").IsEnabled, "Чёрный экран блокирует старт.");
        Click("BlackButton");
        Click("IntroButton");
        Check(Frame.ShowIntro, "Включена заставка.");
        Capture("16-intro");
        Click("StartButton");
        Check(Frame.Phase == ScenePhase.Countdown && !Frame.ShowIntro, "Старт снимает заставку и запускает отсчёт.");
        Pump(250);
        Click("StartButton");
        Check(Frame.Phase == ScenePhase.Ready && Frame.Numbers.Count == 0, "Отмена отсчёта не выбрала номер.");
        Click("UseCountdown");
        Field<NumberField>("CountBox").Text = "3";
        Field<ComboBox>("ModeBox").SelectedIndex = 1;
        Pump(260);
        Click("StartButton");
        Check(Frame.Phase == ScenePhase.Running && !Field<CheckBox>("RehearsalBox").IsEnabled,
            "Ручной режим вращается. Репетиция заблокирована.");
        Capture("15-running");
        Click("BlackButton");
        Pump(260);
        Click("StartButton");
        Until(() => Frame.Phase == ScenePhase.Winner && Frame.Blackout, "Остановленный тираж за чёрной маской.");
        Click("BlackButton");
        Until(() => Field<Button>("ReplayLast").IsEnabled, "Показ подтверждён после снятия маски.");
        var expected = Frame.Numbers.ToArray();
        Check(expected.Distinct().Count() == 3 && expected.Length == 3, "На сцене три разных номера.");
        Capture("18-multiple");
        Field<ComboBox>("AnimationBox").SelectedIndex = 3;
        Click("ReplayLast");
        Check(Frame.Numbers.SequenceEqual(expected) && Frame.Animation == "Перекидное табло",
            "После смены анимации повтор не меняет номера.");
        Pump(300);
        Click("StartButton");
        Click("HistoryTab");
        var history = Field<ListBox>("HistoryList");
        Check(history.Items.Count == 1, "Повтор не добавил запись.");
        Capture("08-history");
        Field<TextBox>("Search").Text = "000" + expected[0];
        Check(history.Items.Count == 1, "Поиск игнорирует ведущие нули.");
        Field<TextBox>("Search").Text = "999999999";
        Check(history.Items.Count == 0, "Фильтр исключает отсутствующий номер.");
        Field<TextBox>("Search").Text = "";
        Field<ComboBox>("Period").SelectedIndex = 2;
        Check(history.Items.Count == 0, "Фильтр по вчерашней дате исключает сегодняшний тираж.");
        Field<ComboBox>("Period").SelectedIndex = 0;
        Click("DrawTab");
        Click("RehearsalBox");
        Click("ManualOverride");
        Field<TextBox>("ManualInput").Text = "7 42 98";
        Field<ComboBox>("ModeBox").SelectedIndex = 0;
        Field<NumberField>("DurationBox").Text = "1";
        Pump(260);
        Capture("17-rehearsal");
        Click("StartButton");
        Until(() => Frame.Phase == ScenePhase.Winner && Field<CheckBox>("RehearsalBox").IsEnabled,
            "Таймер завершил пробный запуск.");
        Check(Frame.Numbers.SequenceEqual([7, 42, 98]), "Ручные номера показаны по порядку.");
        Click("RehearsalBox");
        Check(Frame.Numbers.SequenceEqual(expected), "Выход вернул боевой результат.");
        Click("HistoryTab");
        Check(history.Items.Count == 1, "Репетиции нет в истории.");
        Click("DrawTab");
        return expected;
    }

    private static void CheckRecovery(string folder)
    {
        Guid originalId;
        using (var audio = new SoundController(folder, Console.Error.WriteLine)) audio.Enabled = false;
        using (var store = new SqliteResultStore(folder))
        {
            var engine = new DrawEngine(store);
            engine.Start(new(61, 61));
            Check(engine.Stop(), "Тираж подготовлен и записан перед перезапуском.");
            originalId = engine.Snapshot.Current!.Id;
        }
        Open(folder);
        Check(Frame.Numbers.Count == 0 && Field<TextBlock>("ActionLabel").Text == "Раскрыть результат",
            "При перезапуске нераскрытый результат скрыт до команды.");
        Capture("pending");
        Click("StartButton");
        Until(() => Field<Button>("ReplayLast").IsEnabled && Frame.Numbers.SequenceEqual([61]),
            "Пульт раскрыл сохранённый результат без нового выбора.");
        Click("UseCountdown");
        Field<ComboBox>("ModeBox").SelectedIndex = 1;
        Field<NumberField>("FromBox").Text = "67";
        Field<NumberField>("ToBox").Text = "67";
        Pump(280);
        Click("StartButton");
        Check(Frame.AnimationRow(0, 4).All(label => label == "67"), "Пульт запустил анимационные номера внутри границ 67–67.");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "draws.sqlite3"), Pooling = false, Mode = SqliteOpenMode.ReadWrite
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER test_failure BEFORE INSERT ON draws BEGIN SELECT RAISE(ROLLBACK,'test failure'); END";
            command.ExecuteNonQuery();
            Pump(260);
            Click("StartButton");
            command.CommandText = "DROP TRIGGER test_failure";
            command.ExecuteNonQuery();
            Check(Frame.Numbers.Count == 0 && Field<TextBlock>("ActionLabel").Text == "Повторить запись",
                "Отказ записи не раскрывает второй результат.");
            Capture("save-failed");
            Pump(270);
            Click("StartButton");
        }
        Until(() => Field<Button>("ReplayLast").IsEnabled && Frame.Numbers.SequenceEqual([67]),
            "Повторная запись завершила тот же тираж.");
        window.Close();
        Pump(80);
        using var reopened = new SqliteResultStore(folder);
        var draws = reopened.AllHistory();
        Check(draws.Count == 2 && draws[0].Id == originalId && draws.All(d => d.Revealed),
            "После раскрытия и повторной записи нет дублей.");
    }
}
