using System.IO;
using System.Windows.Media.Imaging;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckScenes(string root)
    {
        foreach (int refreshRate in new[] { 60, 75, 120, 144 })
        {
            long nextTick = -1;
            var displayed = new List<long>();
            int totalTicks = refreshRate * 3;
            for (int i = 0; i <= totalTicks; i++)
            {
                long stamp = (long)i * TimeSpan.TicksPerSecond / refreshRate;
                if (SceneControl.TickDue(ref nextTick, stamp, TimeSpan.TicksPerSecond / 60)) displayed.Add(stamp);
            }
            long expected = 180;
            long maxGap = displayed.Zip(displayed.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Max();
            long allowedGap = ((refreshRate + 59L) / 60) * TimeSpan.TicksPerSecond / refreshRate + 2;
            Check(Math.Abs(displayed.Count - expected) <= 1 && maxGap <= allowedGap,
                $"Анимация держит около 60 Гц при частоте экрана {refreshRate} Гц.");

            long lowPowerTick = -1;
            var lowPowerFrames = new List<long>();
            long lowPowerInterval = TimeSpan.FromSeconds(.032).Ticks;
            for (int i = 0; i <= totalTicks; i++)
            {
                long stamp = (long)i * TimeSpan.TicksPerSecond / refreshRate;
                if (SceneControl.TickDue(ref lowPowerTick, stamp, lowPowerInterval)) lowPowerFrames.Add(stamp);
            }
            long lowPowerGap = lowPowerFrames.Zip(lowPowerFrames.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Max();
            long lowPowerAllowedGap = (long)Math.Ceiling((double)lowPowerInterval * refreshRate / TimeSpan.TicksPerSecond) *
                TimeSpan.TicksPerSecond / refreshRate + 2;
            Check(lowPowerGap >= lowPowerInterval - 2 && lowPowerGap <= lowPowerAllowedGap &&
                lowPowerFrames.Count <= 95 && lowPowerFrames.Count >= 3 * TimeSpan.TicksPerSecond / lowPowerAllowedGap - 1,
                $"Режим экономии держит интервал 32 мс на экране {refreshRate} Гц.");
        }
        Check(!SceneControl.AffectsScene(nameof(SceneFrame.Progress)) && SceneControl.AffectsScene(nameof(SceneFrame.Phase)),
            "Изменение таймера не перерисовывает сцену; смена фазы перерисовывает.");

        string data = Path.Combine(root, "Appearance");
        using (var controller = new AppearanceController(data))
        {
            var preview = new SceneControl(controller);
            var tv = new SceneControl(controller);
            var frame = controller.Frame;
            frame.Celebration = false;
            // Синтетические кадры режимов: одинаковый рендер в Preview и TV, включая пустой Numbers.
            frame.Kind = "Names";
            frame.Candidates = Enumerable.Range(1, 100).Select(i => new SceneItem($"Участник {i:000} с длинным тестовым именем")).ToArray();
            frame.Results = [new SceneItem("Александр — победитель")];
            frame.Phase = ScenePhase.Ready;
            var modeReady = Pixels(Render(preview, 640, 360));
            Check(modeReady.SequenceEqual(Pixels(Render(tv, 640, 360))), "Нечисловой Ready синхронен на Preview и TV.");
            frame.Phase = ScenePhase.Running;
            var modeRunning = Pixels(Render(tv, 640, 360));
            frame.Seconds += 1.3;
            Check(!modeRunning.SequenceEqual(Pixels(Render(tv, 640, 360))), "Нечисловой Running показывает варианты.");
            frame.Phase = ScenePhase.Winner;
            int modeWinnerRendered = 0;
            tv.WinnerRendered += () => modeWinnerRendered++;
            frame.Numbers.Clear();
            var modeWinner = Render(tv, 1920, 1080);
            Check(modeWinnerRendered == 1, "Нечисловой Winner завершает показ без числовых результатов.");
            Save(modeWinner, "mode-names-winner");
            frame.Kind = "Teams";
            frame.Results = Enumerable.Range(1, 10).Select(i => new SceneItem($"Участник {i}", Group: $"Команда {(i + 1) / 2}")).ToArray();
            Save(Render(tv, 1920, 1080), "mode-teams-winner");
            frame.Kind = "Prizes";
            frame.Results = [new SceneItem("Главный длинный и ценный приз", Group: "Мария"), new SceneItem("Подарочный набор", Group: "Иван")];
            Save(Render(tv, 1920, 1080), "mode-prizes-winner");
            CheckModeScenes(controller, preview, tv, root);
            frame.Kind = "Numbers";
            frame.Results = [];
            frame.ShowIntro = true;
            Save(Render(tv, 1920, 1080), "19-tv-intro");
            frame.ShowIntro = false;
            frame.Phase = ScenePhase.Countdown;
            frame.Countdown = 3;
            Save(Render(tv, 1920, 1080), "20-tv-countdown");
            frame.Phase = ScenePhase.Running;
            string[] animations = ["Перебор", "Барабаны", "По разрядам", "Перекидное табло"];
            CheckNumberAnimation(frame, preview, tv, animations);
            foreach (var theme in Enum.GetValues<SceneTheme>())
            {
                controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, theme));
                frame.Numbers.Clear();
                frame.Phase = ScenePhase.Running;
                var variants = new List<byte[]>();
                foreach (string animation in animations)
                {
                    frame.Animation = animation;
                    frame.Progress = .55;
                    var first = Pixels(Render(preview, 640, 360));
                    var second = Pixels(Render(tv, 640, 360));
                    if (!first.SequenceEqual(second))
                        throw new InvalidOperationException($"Разные кадры ТВ и предпросмотра: {theme}, {animation}");
                    if (variants.Any(previous => first.SequenceEqual(previous)))
                        throw new InvalidOperationException($"Совпадают разные анимации: {theme}, {animation}");
                    variants.Add(first);
                    if (theme == SceneTheme.Premium && animation is "Барабаны" or "Перекидное табло")
                        Save(Render(tv, 1920, 1080), animation == "Барабаны" ? "21-tv-reels" : "22-tv-flip");
                }
                Check(variants.Count == 4, $"{theme} — четыре разных анимации, кадры ТВ и предпросмотра совпадают.");
                frame.Phase = ScenePhase.Winner;
                frame.Numbers.Add(42);
                frame.Seconds = .7;
                Save(Render(tv, 1920, 1080), "tv-" + theme);
                var plain = Pixels(Render(tv, 640, 360));
                frame.Celebration = true;
                var festive = Pixels(Render(tv, 640, 360));
                Check(festive.SequenceEqual(Pixels(Render(preview, 640, 360))) && !festive.SequenceEqual(plain),
                    $"{theme} — конфетти видны и синхронны на обоих экранах.");
                Save(Render(tv, 1920, 1080), "confetti-" + theme);
                frame.Seconds = 1.15;
                Check(!festive.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{theme} — конфетти движутся.");
                frame.Seconds = 3;
                Check(plain.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{theme} — через три секунды эффект завершён.");
                frame.Celebration = false;
            }
            controller.Apply(StageScene.Draw, SceneDesign.BuiltIn(StageScene.Draw, SceneTheme.Premium));
            frame.Celebration = true;
            frame.Seconds = .7;
            Save(Render(tv, 1920, 1080), "23-tv-celebration");
            frame.Numbers.Add(83);
            frame.Numbers.Add(97);
            frame.Count = 3;
            Save(Render(tv, 1920, 1080), "24-tv-multiple");
            Save(Render(tv, 768, 1366), "tv-portrait");
            frame.Celebration = false;
            frame.Numbers.Clear();
            frame.Numbers.Add(6);
            frame.Count = 1;
            foreach (string animation in animations)
            {
                frame.Animation = animation;
                frame.Phase = ScenePhase.Running;
                frame.Phase = ScenePhase.Winner;
                int beforeRender = modeWinnerRendered;
                var first = Pixels(Render(tv, 640, 360));
                Check(modeWinnerRendered == beforeRender + 1, $"{animation}: результат показан в первом кадре.");
                frame.Seconds = .25;
                var settled = Pixels(Render(tv, 640, 360));
                Check(!first.SequenceEqual(settled), $"{animation}: короткое движение завершилось на результате.");
                frame.Digits = 1;
                Check(settled.SequenceEqual(Pixels(Render(tv, 640, 360))), $"{animation}: номер 6 не дополнен нулями.");
                frame.Digits = 3;
            }
            Save(Render(tv, 1920, 1080), "natural-number-6");
            frame.Numbers.Add(20);
            frame.Numbers.Add(107);
            frame.Numbers.Add(1000);
            frame.SessionSummary = true;
            frame.Celebration = true;
            int beforeSummary = modeWinnerRendered;
            frame.Seconds = 0;
            var summary = Pixels(Render(tv, 640, 360));
            frame.Digits = 9;
            frame.Seconds = 1.5;
            Check(summary.SequenceEqual(Pixels(Render(tv, 640, 360))) && modeWinnerRendered == beforeSummary,
                "Итоги сессии сохраняют длину каждого номера, отключают анимацию и подтверждение победителя.");
            Save(Render(tv, 1920, 1080), "session-summary");
            frame.SessionSummary = false;
            frame.Celebration = false;
            Check(!summary.SequenceEqual(Pixels(Render(tv, 640, 360))), "Итоги сессии имеют отдельный заголовок.");
            frame.Count = 100;
            frame.Digits = 9;
            frame.GridLayout = true;
            frame.Numbers.Clear();
            for (int i = 0; i < 100; i++) frame.Numbers.Add(999999900 + i);
            var hundred = Render(tv, 1920, 1080);
            Save(hundred, "tv-100");
            frame.Numbers[^1] = 123456789;
            Check(!Pixels(hundred).SequenceEqual(Pixels(Render(tv, 1920, 1080))), "На ТВ виден и сотый девятизначный номер.");
            frame.Blackout = true;
            var black = Pixels(Render(tv, 640, 360));
            Check(black.Where((_, i) => i % 4 != 3).All(c => c == 0), "Чёрная маска закрывает всю сцену.");
            frame.Blackout = false;

            var before = controller.Design(StageScene.Draw);
            var title = controller.GetLayers(StageScene.Intro).First(layer => layer.Kind == "Text");
            controller.SetLayer(StageScene.Intro, title with { Text = "Фестиваль", X = 920 });
            Check(controller.Design(StageScene.Draw) == before, "Редактирование заставки не меняет розыгрыш.");
            Check(controller.Undo(StageScene.Intro) && controller.GetLayers(StageScene.Intro).Contains(title),
                "Отмена возвращает слой.");
            Check(controller.Undo(StageScene.Intro, true), "Повтор правки.");
            controller.SaveTemplate(StageScene.Intro, "Фестиваль");
            Check(controller.Flush(), "Оформление сохранено.");
        }
        using var restored = new AppearanceController(data);
        Check(restored.Templates.Single().Name == "Фестиваль" &&
            restored.GetLayers(StageScene.Intro).Any(l => l.Text == "Фестиваль" && l.X == 920) &&
            restored.GetStyle(StageScene.Draw).Theme == SceneTheme.Premium, "Сцены и шаблон восстановлены из Data.");
    }

    private static void CheckNumberAnimation(SceneFrame frame, SceneControl preview, SceneControl tv, string[] animations)
    {
        foreach (var (from, to, count) in new[] { (0, 0, 1), (7, 12, 6), (7, 12, 10), (1, 150, 100), (0, 999_999_999, 100) })
        {
            frame.StartNumberAnimation(from, to);
            bool valid = true;
            for (int step = -1; step <= 100; step++)
            {
                var row = frame.AnimationRow(step, count);
                valid &= row.Length == count && row.Distinct().Count() == Math.Min(count, to - from + 1) &&
                    row.All(label => int.TryParse(label, out int n) && n >= from && n <= to && n.ToString() == label);
            }
            Check(valid, $"Визуальные числа {from}…{to}: допустимые значения, натуральная длина и максимум уникальных позиций.");
        }
        frame.StartNumberAnimation(1, 150);
        var sequence = frame.AnimationRow(0, 100);
        frame.StartNumberAnimation(1, 150);
        Check(!sequence.SequenceEqual(frame.AnimationRow(0, 100)), "Новый запуск меняет визуальный ряд.");
        frame.Digits = 1;
        Check(frame.AnimationDigits == 3, "Диапазон до 150 помещается при настройке одного разряда.");
        frame.Phase = ScenePhase.Running;
        frame.Count = 1;
        for (int i = 0; i < animations.Length; i++)
        {
            frame.Animation = animations[i];
            frame.Seconds = .72;
            var rendered = Pixels(Render(preview, 640, 360));
            Check(rendered.SequenceEqual(Pixels(Render(tv, 640, 360))), $"Синхронный показ целых чисел: {animations[i]}.");
            Save(Render(preview, 1920, 1080), $"number-range-{i + 1}");
        }
        frame.Animation = "По разрядам";
        foreach (var (from, to) in new[] { (7, 7), (123, 123), (1, 150) })
        {
            frame.StartNumberAnimation(from, to);
            byte[]? previous = null;
            for (int tick = 0; tick < 8; tick++)
            {
                // All eight frames share AnimationRow(0). Only the moving highlight can change them.
                frame.Seconds = tick / 60d;
                var pixels = Pixels(Render(preview, 640, 360));
                if (previous != null && previous.SequenceEqual(pixels))
                    throw new InvalidOperationException($"Подсветка остановилась: {from}…{to}, кадр {tick}.");
                previous = pixels;
            }
            Check(previous!.SequenceEqual(Pixels(Render(tv, 640, 360))),
                $"По разрядам: восемь движущихся кадров внутри одного значения, ТВ совпадает ({from}…{to}).");
        }
        frame.StartNumberAnimation(0, 999_999_999);
        frame.Count = 100;
        foreach (var effect in animations)
        {
            frame.Animation = effect;
            Check(Pixels(Render(preview, 640, 360)).SequenceEqual(Pixels(Render(tv, 640, 360))), $"100 больших чисел: {effect}.");
        }
        frame.StartNumberAnimation(1, 100);
        frame.Count = 1;
        frame.Digits = 3;
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }
}
