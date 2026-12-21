using System.IO;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Randomizer;
using Randomizer.Core;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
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
