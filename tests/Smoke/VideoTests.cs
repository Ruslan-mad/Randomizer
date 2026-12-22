using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckVideo(string root, string videoPath)
    {
        if (!File.Exists(videoPath)) throw new FileNotFoundException("Тестовое видео не найдено.", videoPath);
        var folder = Path.Combine(root, "Video");
        using var controller = new AppearanceController(folder);
        var frame = controller.Frame;
        frame.Phase = ScenePhase.Running;
        frame.Animation = "Барабаны";
        var tv = Host(new SceneControl(controller), 1920, 1080);
        var preview = Host(new SceneControl(controller), 640, 360);
        try
        {
            Pump(380);
            Console.WriteLine($"ENV   {Environment.OSVersion}, .NET {Environment.Version}, WPF tier {RenderCapability.Tier >> 16}, {Environment.ProcessorCount} логических процессоров");
            Console.WriteLine("PERF  События CompositionTarget.Rendering двух окон 1920×1080 и 640×360. Частота событий не равна частоте кадров физического ТВ.");
            Measure("Статичный фон");
            var path = Wait(controller.ImportAsync(videoPath));
            Check(!Path.IsPathRooted(path) && File.Exists(Path.Combine(folder, path)), "Видео скопировано в Data по относительному пути.");
            const StageScene scene = StageScene.Draw;
            if (!Wait(controller.PrepareVideo(scene, path))) throw new InvalidOperationException(controller.Error);
            var style = controller.GetStyle(scene) with { Background = Backdrop.Video, File = path, Loop = true, Volume = 0 };
            controller.Apply(scene, controller.Design(scene) with { Style = style });
            var player = controller.Player(style)!;
            Check(player.HasVideo && player.NaturalVideoWidth == 1920 && player.NaturalVideoHeight == 1080 &&
                  player.IsMuted && player.NaturalDuration.HasTimeSpan, "MediaOpened подтвердил поток 1920×1080 без звука.");
            int loopTimeout = (int)Math.Ceiling(player.NaturalDuration.TimeSpan.TotalMilliseconds) + 6000;
            Until(() => player.Position.TotalSeconds > .22, "Позиция видео изменяется после Play.");
            controller.Pause(style, true);
            Pump(80);
            var paused = player.Position;
            Pump(220);
            Check(controller.Paused(style) && (player.Position - paused).Duration().TotalSeconds < .06, "Пауза удерживает позицию.");
            player.Position = TimeSpan.FromSeconds(1.3);
            Until(() => Math.Abs(player.Position.TotalSeconds - 1.3) < .15, "Перемотка в паузе работает.");
            controller.Pause(style, false);
            int loops = 0;
            player.MediaEnded += (_, _) => loops++;
            Check(((SceneControl)tv.Content).Controller.Player(style) == player && ((SceneControl)preview.Content).Controller.Player(style) == player,
                "ТВ и предпросмотр показывают общий видеопоток.");
            for (int pass = 1; pass <= 3; pass++)
            {
                Until(() => loops >= pass && player.Position.TotalSeconds is > .05 and < 1,
                    $"Цикл {pass}: видео воспроизводится с начала.", loopTimeout);
            }
            Measure("Видеофон");
            var secondPath = Wait(controller.ImportAsync(videoPath));
            var firstRequest = controller.PrepareVideo(StageScene.Intro, secondPath);
            var currentRequest = controller.PrepareVideo(StageScene.Summary, secondPath);
            Check(Wait(currentRequest) && !Wait(firstRequest), "Два запроса одного файла используют одно открытие. Последний запрос получает результат.");
            int preparedAt = loops;
            Until(() => loops > preparedAt, "Активный фон повторился между подготовкой и сменой оформления.", loopTimeout);
            var unused = style with { File = secondPath };
            Check(controller.Player(unused) != null, "Повтор активного видео сохраняет подготовленный плеер.");
            controller.SetStyle(scene, style = style with { Dim = .1 });
            Check(controller.Player(unused) == null && controller.Player(style) == player,
                "Правка общего фона закрывает невыбранное видео без перезапуска активного.");

            void Held(MediaPlayer video, string message)
            {
                Pump(90);
                var position = video.Position;
                Pump(190);
                Check((video.Position - position).Duration() < TimeSpan.FromMilliseconds(55), $"{message} {position.TotalSeconds:F3} → {video.Position.TotalSeconds:F3} с.");
            }
            void Moving(MediaPlayer video, string message)
            {
                var position = video.Position;
                Until(() => (video.Position - position).Duration() > TimeSpan.FromMilliseconds(120), message);
            }

            player.Position = TimeSpan.FromSeconds(1.1);
            Until(() => player.Position.TotalSeconds is > 1.18 and < 1.6, "Видео после перемотки воспроизводится в середине ролика.");
            void SwitchScene(Action change, string message)
            {
                var position = player.Position;
                int before = loops;
                var clock = Stopwatch.StartNew();
                change();
                Until(() => player.Position - position > TimeSpan.FromMilliseconds(120), message);
                Check(loops == before && (player.Position - position - clock.Elapsed).Duration() < TimeSpan.FromMilliseconds(140) &&
                    Enum.GetValues<StageScene>().All(target => controller.Player(controller.GetStyle(target)) == player),
                    "При переключении сцены общий плеер продолжает с прежней позиции.");
            }
            SwitchScene(() => frame.ShowIntro = true, "Общее видео продолжает показ на заставке.");
            SwitchScene(() => { frame.ShowIntro = false; frame.SessionSummary = true; }, "Общее видео продолжает показ на итогах.");
            SwitchScene(() => frame.SessionSummary = false, "Общее видео продолжает показ при возврате к розыгрышу.");

            frame.Blackout = true;
            Held(player, "Чёрный экран приостановил видео.");
            frame.Blackout = false;
            Moving(player, "Снятие чёрного экрана возобновило видео.");
            controller.SetStyle(scene, style with { Visible = false });
            Held(player, "Скрытый фон не воспроизводится.");
            controller.SetStyle(scene, style);
            Moving(player, "Повторный показ фона возобновил видео.");
            controller.Pause(style, true);
            controller.SetStyle(StageScene.Summary, style = style.WithBackdropOffset(150, -90));
            Pump(75);
            var expectedVideo = new Rect(150, -90, 1920, 1080);
            Check(controller.Player(style) == player &&
                VideoBounds(VisualTreeHelper.GetDrawing((SceneControl)tv.Content)) == expectedVideo &&
                VideoBounds(VisualTreeHelper.GetDrawing((SceneControl)preview.Content)) == expectedVideo,
                "Смещение общего видео одинаково на ТВ и в предпросмотре. Плеер сохраняется.");
            Held(player, "Смещение фона не сбрасывает ручную паузу.");
            controller.Pause(style, false);
            var editor = new SceneControl(controller) { Editing = StageScene.Intro };
            var editorHost = Host(editor, 320, 180);
            try
            {
                frame.Blackout = true;
                Moving(player, "Редактор показывает видео при чёрном экране.");
                Check(player.IsMuted, "Видео редактора без звука при чёрном экране.");
                editor.Editing = StageScene.Summary;
                Moving(player, "Переключение вкладок редактора сохраняет общий видеопоток.");
                editor.Visibility = Visibility.Collapsed;
                Held(player, "Когда эфир чёрный, скрытие редактора приостанавливает видео.");
                frame.Blackout = false;
                Moving(player, "Эфир выводит видео при скрытом редакторе.");
            }
            finally { editorHost.Close(); }
            controller.Pause(style, true);
            frame.ShowIntro = true;
            frame.SessionSummary = true;
            frame.ShowIntro = false;
            Held(player, "Ручная пауза сохраняется при смене сцены.");
            frame.SessionSummary = false;
            controller.Pause(style, false);
            Check(controller.Flush(), "Оформление с общим видео сохранено.");
            style = style with { Loop = false };
            controller.Apply(scene, controller.Design(scene) with { Style = style });
            player.Position = player.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(260);
            Until(() => controller.Paused(style), "Без цикла видео останавливается в конце.");
            frame.Blackout = true;
            frame.Blackout = false;
            Held(player, "Конец видео без цикла сохраняется после чёрного экрана.");
            var properties = new AppearanceEditorControl(controller);
            var propertiesHost = Host(properties, 1000, 700);
            try
            {
                var timer = (DispatcherTimer)typeof(AppearanceEditorControl)
                    .GetField("_timer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(properties)!;
                Check(!timer.IsEnabled, "Таймер позиции выключен при выбранном текстовом слое.");
                Click(Descendants<Button>(properties).Single(b => b.Content is string title && title.Trim().EndsWith("Общий фон", StringComparison.Ordinal)));
                Check(timer.IsEnabled, "Таймер позиции запущен при показе ползунка видео.");
                var loop = Descendants<CheckBox>(properties).Single(b => Equals(b.Content, "Зациклить"));
                Click(loop);
                Until(() => !controller.Paused(style) && player.Position.TotalSeconds is > .06 and < .75,
                    "Включение цикла в редакторе после окончания запускает видео с начала.");
                controller.Pause(style, true);
                Click(loop);
                Click(loop);
                Held(player, "Переключение цикла сохраняет ручную паузу.");
                controller.Pause(style, false);
                Click(loop);
                controller.Seek(style, player.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(300));
                Until(() => controller.Paused(style), "Выключение цикла останавливает следующий проход в конце.");
                var slider = Descendants<Slider>(properties).Single(s => Math.Abs(s.Maximum - player.NaturalDuration.TimeSpan.TotalSeconds) < .001);
                slider.Value = .8;
                Check(controller.EditorPosition(style, player) == TimeSpan.FromSeconds(.8), "Ползунок передал выбранную позицию.");
                Pump(420);
                Check(controller.Paused(style) &&
                    Math.Abs(slider.Value - .8) < .06, $"Перемотка на паузе сохраняет выбранную позицию ползунка ({player.Position.TotalSeconds:F3} / {slider.Value:F3} с).");
                properties.Visibility = Visibility.Collapsed;
                Check(!timer.IsEnabled, "Скрытие редактора выключает таймер позиции.");
                controller.Seek(style, TimeSpan.FromSeconds(1.05));
                properties.Visibility = Visibility.Visible;
                Check(timer.IsEnabled && Math.Abs(slider.Value - 1.05) < .001,
                    "При показе редактор синхронизирует позицию сразу.");
                var resume = Descendants<Button>(properties).Single(b => Equals(b.Content, "Пуск"));
                CheckResumeAfterSeek(resume, player, TimeSpan.FromSeconds(slider.Value));
            }
            finally { propertiesHost.Close(); }
            CheckVideoRestore(root, videoPath);
            var closingProject = new AppearanceController(Path.Combine(root, "ClosingVideoProject"));
            string closingPath = Wait(closingProject.ImportAsync(videoPath));
            var openingDuringClose = closingProject.PrepareVideo(StageScene.Draw, closingPath);
            closingProject.Dispose();
            Check(!Wait(openingDuringClose), "Закрытие проекта отменяет открытие фонового видео.");
            string broken = Path.Combine(folder, "broken.mp4");
            File.WriteAllText(broken, "not a media stream");
            Check(!Wait(controller.PrepareVideo(scene, "broken.mp4")) && controller.Error != null &&
                controller.Player(style) == player, "Повреждённый файл отклонён. Прежний видеопоток сохранён.");
        }
        finally
        {
            tv.Close();
            preview.Close();
            Pump(80);
        }
    }

    private static Rect? VideoBounds(Drawing? drawing) => drawing switch
    {
        VideoDrawing video => video.Rect,
        DrawingGroup group => group.Children.Select(VideoBounds).FirstOrDefault(rect => rect.HasValue),
        _ => null
    };

    private static void CheckVideoRestore(string root, string videoPath)
    {
        using var controller = new AppearanceController(Path.Combine(root, "RestoreVideo"));
        controller.Frame.ShowIntro = true;
        var path = Wait(controller.ImportAsync(videoPath));
        var scene = new SceneControl(controller);
        var host = Host(scene, 320, 180);
        try
        {
            var design = controller.Design(StageScene.Intro);
            controller.Apply(StageScene.Intro, design with
            {
                Style = design.Style with { Background = Backdrop.Video, File = path }
            });
            var video = controller.Design(StageScene.Intro);
            Until(() => HasVideo(VisualTreeHelper.GetDrawing(scene)), "Поздняя загрузка видео обновляет уже видимую заставку.");
            controller.Apply(StageScene.Intro, design);
            Pump(75);
            Check(!HasVideo(VisualTreeHelper.GetDrawing(scene)), "После смены темы старый видеокадр удалён.");
            Check(controller.Undo(StageScene.Intro) && video == controller.Design(StageScene.Intro),
                "Отмена вернула прежнее оформление заставки.");
            Until(() => HasVideo(VisualTreeHelper.GetDrawing(scene)), "После отмены заставка выводит новый плеер прежнего оформления.");
        }
        finally { host.Close(); }

        static bool HasVideo(Drawing? drawing) =>
            drawing is VideoDrawing || drawing is DrawingGroup group && group.Children.Any(HasVideo);
    }

    private static void CheckResumeAfterSeek(Button resume, MediaPlayer player, TimeSpan target)
    {
        var clock = Stopwatch.StartNew();
        // Sample before pumping the dispatcher. Click() also pumps it and can miss the seek.
        resume.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, resume));
        var first = player.Position;
        var last = first;
        var min = first;
        var tolerance = TimeSpan.FromMilliseconds(60);
        bool inRange = first >= target - tolerance && first <= target + clock.Elapsed + tolerance;
        int advances = 0;
        var startup = TimeSpan.Zero;
        // The decoder may hold the requested position while preparing its first frame.
        while (inRange && clock.Elapsed < TimeSpan.FromSeconds(4) &&
               (advances < 2 || last - target < TimeSpan.FromMilliseconds(180)))
        {
            Pump(20);
            var position = player.Position;
            if (position < min) min = position;
            inRange = position >= target - tolerance && position <= target + clock.Elapsed + tolerance &&
                position >= last - tolerance;
            if (position - last > TimeSpan.FromMilliseconds(3))
            {
                if (advances == 0) startup = clock.Elapsed;
                advances++;
            }
            last = position;
        }
        Check(inRange && advances >= 2 && last - target >= TimeSpan.FromMilliseconds(180),
            $"Пуск продолжает с позиции ползунка: цель {target.TotalMilliseconds:F0} мс, " +
            $"сразу после команды {first.TotalMilliseconds:F0} мс, минимум {min.TotalMilliseconds:F0} мс, " +
            $"первое движение через {startup.TotalMilliseconds:F0} мс, " +
            $"последняя позиция {last.TotalMilliseconds:F0} мс через {clock.ElapsedMilliseconds} мс.");
    }

    private static T Wait<T>(Task<T> task)
    {
        var clock = Stopwatch.StartNew();
        while (!task.IsCompleted && clock.Elapsed.TotalSeconds < 18) Pump(20);
        if (!task.IsCompleted) throw new TimeoutException("Превышено время ожидания медиаплеера.");
        return task.GetAwaiter().GetResult();
    }

    private static Window Host(FrameworkElement scene, int width, int height)
    {
        var host = new Window
        {
            Width = width,
            Height = height,
            Content = scene,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -16000,
            Top = -16000
        };
        host.Show();
        return host;
    }

    private static void Measure(string name)
    {
        using var process = Process.GetCurrentProcess();
        int frames = 0;
        var last = TimeSpan.MinValue;
        void Rendered(object? sender, EventArgs e)
        {
            var stamp = ((RenderingEventArgs)e).RenderingTime;
            if (stamp == last) return;
            last = stamp;
            frames++;
        }
        var initial = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        var sampler = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var memory = new List<double>();
        var previousCpu = initial;
        double previousSeconds = 0, peak = 0;
        sampler.Tick += (_, _) =>
        {
            process.Refresh();
            var elapsed = watch.Elapsed.TotalSeconds;
            var used = process.TotalProcessorTime;
            var load = (used - previousCpu).TotalSeconds / (elapsed - previousSeconds) / Environment.ProcessorCount;
            peak = Math.Max(peak, load * 100);
            previousSeconds = elapsed;
            previousCpu = used;
            memory.Add(process.WorkingSet64 / 1048576d);
        };
        sampler.Start();
        CompositionTarget.Rendering += Rendered;
        try { Pump(3000); }
        finally { CompositionTarget.Rendering -= Rendered; sampler.Stop(); }
        watch.Stop();
        process.Refresh();
        var seconds = watch.Elapsed.TotalSeconds;
        var cpu = (process.TotalProcessorTime - initial).TotalSeconds / seconds / Environment.ProcessorCount * 100;
        Console.WriteLine($"PERF  {name}, {seconds:F2} с, {frames} событий, {frames / seconds:F1} Гц, " +
            $"CPU среднее/пик {cpu:F1}/{peak:F1}%, рабочая память среднее/пик {memory.Average():F1}/{memory.Max():F1} МиБ.");
    }
}
