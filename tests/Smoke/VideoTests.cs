using System.Diagnostics;
using System.IO;
using System.Windows;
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
            Until(() => loops > 0 && player.Position.TotalSeconds is > .05 and < 1, "Цикл перезапустил видеопоток.");
            Measure("Видеофон");
            Check(controller.Flush(), "Оформление с видео сохранено.");
            style = style with { Loop = false };
            controller.Apply(scene, controller.Design(scene) with { Style = style });
            player.Position = player.NaturalDuration.TimeSpan - TimeSpan.FromMilliseconds(260);
            Until(() => controller.Paused(style), "Без цикла видео останавливается в конце.");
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

    private static T Wait<T>(Task<T> task)
    {
        var clock = Stopwatch.StartNew();
        while (!task.IsCompleted && clock.Elapsed.TotalSeconds < 18) Pump(20);
        if (!task.IsCompleted) throw new TimeoutException("Превышено время ожидания медиаплеера.");
        return task.GetAwaiter().GetResult();
    }

    private static Window Host(SceneControl scene, int width, int height)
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
