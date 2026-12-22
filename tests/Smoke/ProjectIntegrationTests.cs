using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls;
using Randomizer;
using Randomizer.Core;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckProjectIntegration(string root)
    {
        var fixture = Path.Combine(root, "ProjectIntegration");
        var working = Path.Combine(fixture, "Working");
        var machine = Path.Combine(fixture, "Machine");
        Directory.CreateDirectory(machine);
        File.WriteAllText(Path.Combine(machine, "display.json"), """{"Screen":"TEST LOCAL SCREEN","HideCursor":false}""");
        var archive = Path.Combine(fixture, "Контроль.randomizer");
        var secondArchive = Path.Combine(fixture, "Другой.randomizer");
        var photo = Path.Combine(fixture, "Наталья.png");
        var pixels = new RenderTargetBitmap(20, 20, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) context.DrawRectangle(Brushes.Teal, null, new Rect(0, 0, 20, 20));
        pixels.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using (var image = File.Create(photo)) encoder.Save(image);
        var imageBytes = File.ReadAllBytes(photo);
        var customAudio = Path.Combine("Audio", "Сигнал.wav");
        byte[] audioBytes;
        string background;
        string winnerPhoto;
        var invalid = Path.Combine(fixture, "Испорченный.randomizer");
        File.WriteAllText(invalid, "не проект");
        var fresh = Wait(EventPackageSession.CreateAsync(working));
        OpenSession(fresh, machine, working);
        bool normalClose = false;
        try
        {
            Pump(380);
            Check(Field<TextBlock>("ProjectName").Text == "Без имени" && Field<TextBlock>("ProjectStatus").Text == "" &&
                Frame.Numbers.Count == 0, "Чистый проект запускается без тиражей и без признака изменений.");
            Check(Field<CheckBox>("HidePointer").IsChecked == false, "Пульт прочитал параметры экрана этого компьютера.");
            Field<NumberField>("FromBox").Text = "7";
            Field<NumberField>("ToBox").Text = "7";
            Field<ComboBox>("ModeBox").SelectedIndex = 1;
            Click("UseCountdown");
            Pump(300);
            Click("StartButton");
            Pump(260);
            Click("StartButton");
            Until(() => Frame.Numbers.SequenceEqual([7]) && Field<Button>("ReplayLast").IsEnabled, "Проект записал и показал тираж.");
            Field<ComboBox>("KindBox").SelectedIndex = 3;
            var importing = (Task)Invoke("ImportPhotoFiles", (object)new[] { photo })!;
            Until(() => importing.IsCompleted, "Фото добавлено в список участников проекта.");
            importing.GetAwaiter().GetResult();
            Pump(320);
            Click("StartButton");
            Until(() => Frame.Phase == ScenePhase.Running, "Фоторозыгрыш запущен.");
            Pump(260);
            Click("StartButton");
            Until(() => Frame.Results.SingleOrDefault()?.Label == "Наталья" && Field<Button>("ReplayLast").IsEnabled,
                "Проект записал и показал результат с фотографией.");
            winnerPhoto = Store().AllHistory().Single(result => result.Kind == DrawKind.Photos).Items!.Single().ImagePath!;
            background = Wait(Preview.Controller.ImportAsync(photo));
            Preview.Controller.Apply(StageScene.Intro, Preview.Controller.Design(StageScene.Intro) with
            {
                Style = Preview.Controller.SharedStyle with { Background = Backdrop.Image, File = background }
            });
            Check(Preview.Controller.SaveThemeAs("Переносимая тема"), "Пользовательская тема сохранена в общей библиотеке.");
            audioBytes = File.ReadAllBytes(Path.Combine(fresh.DataPath, "Sounds", "Win-v2.wav"));
            SetCustomAudio(fresh, audioBytes);
            Check(Wait((Task<bool>)Invoke("SaveProjectAsync", archive)!) && File.Exists(archive),
                "Первое сохранение создаёт файл .randomizer.");
            Capture("project-photo");
            var before = File.GetLastWriteTimeUtc(archive);
            Field<NumberField>("FromBox").Text = "8";
            Field<NumberField>("ToBox").Text = "9";
            Until(() => File.GetLastWriteTimeUtc(archive) > before && Field<TextBlock>("ProjectStatus").Text == "Сохранён",
                "Правка параметров сохраняется в тот же файл автоматически.", 12000);
            var after = File.GetLastWriteTimeUtc(archive);
            Pump(2000);
            Check(File.GetLastWriteTimeUtc(archive) == after, "Автосохранение в покое не перезаписывает готовый проект.");
            var open = (Task)Invoke("ChangeProjectAsync", invalid)!;
            Until(() => open.IsCompleted, "Открытие повреждённого файла завершилось.");
            open.GetAwaiter().GetResult();
            Check(window.IsVisible && Field<TextBlock>("ProjectName").Text == "Контроль" &&
                Field<NumberField>("FromBox").Value == 8 && File.GetLastWriteTimeUtc(archive) == after,
                "Повреждённый файл не закрывает текущий проект и не заменяет его содержимое.");
            normalClose = true;
        }
        finally { CloseSession(fresh, normalClose); }

        File.Delete(photo);
        var reopened = Wait(EventPackageSession.OpenAsync(archive, Path.Combine(fixture, "TransferWorking")));
        OpenSession(reopened, Path.Combine(fixture, "TransferMachine"), working);
        normalClose = false;
        try
        {
            Check(Store().AllHistory().Any(draw => draw.Numbers.SequenceEqual([7])) &&
                Frame.Results.Single().Label == "Наталья" && Field<NumberField>("FromBox").Value == 8 &&
                Field<NumberField>("ToBox").Value == 9, "Повторное открытие возвращает историю, текущий результат и параметры тиража.");
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(reopened.DataPath, "settings.json")));
            Check(!settings.RootElement.TryGetProperty("Screen", out _) &&
                !settings.RootElement.TryGetProperty("AutoOpen", out _) && !settings.RootElement.TryGetProperty("Restore", out _) &&
                !File.Exists(Path.Combine(reopened.DataPath, "updates.json")), "Файл проекта не содержит настроек подключения экрана и обновлений.");
            Check(File.ReadAllBytes(Path.Combine(reopened.DataPath, winnerPhoto)).SequenceEqual(imageBytes) &&
                Field<ListBox>("PhotoList").Items.Count == 1, "Фотография доступна в восстановленном списке и в истории.");
            Check(Preview.Controller.SharedStyle.Background == Backdrop.Image &&
                Preview.Controller.SharedStyle.File == background &&
                Preview.Controller.CurrentThemeName == "Переносимая тема" && !Preview.Controller.CanSaveTheme &&
                File.ReadAllBytes(Path.Combine(reopened.DataPath, background)).SequenceEqual(imageBytes),
                "Пакет восстанавливает фон и снимок общей темы без исходников или библиотеки.");
            Check(Sound().ReferencedFiles().Contains(customAudio) &&
                File.ReadAllBytes(Path.Combine(reopened.DataPath, customAudio)).SequenceEqual(audioBytes),
                "Пакет восстанавливает назначение пользовательского звука и сам WAV.");
            normalClose = true;
        }
        finally { CloseSession(reopened, normalClose); }

        var empty = Wait(EventPackageSession.CreateAsync(working));
        OpenSession(empty, machine, working);
        normalClose = false;
        try
        {
            Check(Frame.Numbers.Count == 0 && Field<TextBlock>("ProjectStatus").Text == "", "Следующий новый проект чистый.");
            Check(Wait((Task<bool>)Invoke("SaveProjectAsync", secondArchive)!), "Пустой проект сохраняется без правок темы.");
            Capture("project-console");
            Field<NumberField>("FromBox").Text = "55";
            Field<NumberField>("ToBox").Text = "55";
            Field<ComboBox>("ModeBox").SelectedIndex = 1;
            Click("UseCountdown");
            Pump(300);
            Click("StartButton");
            Pump(260);
            Click("StartButton");
            Until(() => Frame.Numbers.SequenceEqual([55]) && Field<Button>("ReplayLast").IsEnabled, "Новый проект записал отдельный тираж.");
            Check(Wait((Task<bool>)Invoke("SaveProjectAsync", secondArchive)!), "Второй проект сохранён отдельно.");
            var previous = window;
            var change = (Task)Invoke("ChangeProjectAsync", archive)!;
            Until(() => change.IsCompleted && Application.Current.MainWindow != previous && !Directory.Exists(empty.DataPath),
                "Смена рабочего проекта закрыла старое окно и временную папку.");
            change.GetAwaiter().GetResult();
            window = (MainWindow)Application.Current.MainWindow;
            Check(Store().AllHistory().Any(draw => draw.Numbers.SequenceEqual([7])) &&
                Store().AllHistory().All(draw => !draw.Numbers.Contains(55)), "При смене проекта истории тиражей остались раздельными.");
            normalClose = true;
        }
        finally
        {
            var session = (EventPackageSession)typeof(MainWindow)
                .GetField("projectSession", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            CloseSession(session, normalClose);
        }

        object? Invoke(string method, params object?[] parameters) =>
            typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, parameters);

        SqliteResultStore Store() => (SqliteResultStore)typeof(MainWindow)
            .GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

        SoundController Sound() => (SoundController)typeof(MainWindow)
            .GetField("sound", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

        void SetCustomAudio(EventPackageSession session, byte[] bytes)
        {
            var path = Path.Combine(session.DataPath, customAudio);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            var sound = Sound();
            var options = typeof(SoundController).GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(sound)!;
            var events = (System.Collections.IDictionary)options.GetType().GetProperty("Events")!.GetValue(options)!;
            var win = events["Win"]!;
            win.GetType().GetProperty("File")!.SetValue(win, customAudio);
            sound.Volume--;
        }
    }

    private static void CheckProjectVideo(string root, string videoPath)
    {
        var fixture = Path.Combine(root, "ProjectVideo");
        var working = Path.Combine(fixture, "Working");
        var project = Path.Combine(fixture, "Видео.randomizer");
        var source = Path.Combine(fixture, Path.GetFileName(videoPath));
        Directory.CreateDirectory(fixture);
        File.Copy(videoPath, source);
        var session = Wait(EventPackageSession.CreateAsync(working));
        string media;
        OpenSession(session, Path.Combine(fixture, "Machine"), working);
        bool saved = false;
        try
        {
            var controller = Preview.Controller;
            media = Wait(controller.ImportAsync(source));
            Check(Wait(controller.PrepareVideo(StageScene.Draw, media)), "Проект принял тестовый видеофайл.");
            controller.SetStyle((controller.SharedStyle with { Background = Backdrop.Video, File = media, Loop = true, Volume = 0 })
                .WithBackdropOffset(245, -130));
            Check(Wait((Task<bool>)typeof(MainWindow).GetMethod("SaveProjectAsync",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [project])!),
                "Архив .randomizer сохранён с настоящим видео.");
            saved = true;
        }
        finally { CloseSession(session, saved); }
        File.Delete(source);
        var reopened = Wait(EventPackageSession.OpenAsync(project, Path.Combine(fixture, "TransferWorking")));
        OpenSession(reopened, Path.Combine(fixture, "TransferMachine"), working);
        try
        {
            var controller = Preview.Controller;
            var style = controller.SharedStyle;
            Check(style.Background == Backdrop.Video && style.File == media && Enum.GetValues<StageScene>()
                .All(scene => controller.GetStyle(scene) == style), "После переноса ролик назначен общим фоном всех трёх сцен.");
            Check(style.OffsetX == 245 && style.OffsetY == -130, "После переноса сохранено положение видеофона на холсте.");
            Until(() => controller.Player(style) is { NaturalVideoWidth: 1920, NaturalVideoHeight: 1080 } player &&
                player.Position > TimeSpan.FromMilliseconds(200), "Открытый проект воспроизводит встроенный ролик 1080p.");
            var video = controller.Player(style)!;
            var before = video.Position;
            Click("IntroButton");
            Until(() => Frame.ShowIntro && ReferenceEquals(controller.Player(controller.GetStyle(StageScene.Intro)), video) &&
                video.Position - before > TimeSpan.FromMilliseconds(100), "При переходе на заставку общий ролик продолжает играть с той же позиции.");
        }
        finally { CloseSession(reopened, normal: true); }

    }

    private static void OpenSession(EventPackageSession session, string machine, string working)
    {
        var factory = typeof(MainWindow).GetMethod("ForProject", BindingFlags.Static | BindingFlags.NonPublic)!;
        Directory.CreateDirectory(machine);
        window = (MainWindow)factory.Invoke(null, [session, machine, working, false])!;
        window.ShowActivated = window.ShowInTaskbar = false;
        window.Left = window.Top = -16000;
        Application.Current.MainWindow = window;
        window.Show();
        Pump(120);
    }

    private static void CloseSession(EventPackageSession session, bool normal)
    {
        if (!normal)
            typeof(MainWindow).GetField("projectCloseApproved", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(window, true);
        window.Close();
        Until(() => !window.IsVisible && !Directory.Exists(session.DataPath), "Окно закрыто, временная папка проекта удалена.");
    }
}
