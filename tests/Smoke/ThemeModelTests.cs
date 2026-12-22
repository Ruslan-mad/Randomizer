using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckThemeModel(string root)
    {
        string path = Path.Combine(root, "Themes");
        Guid saved;
        using (var c = new AppearanceController(path))
        {
            Check(c.OpenBuiltIn(SceneTheme.Neon) && !c.ThemeEdited && !c.CanSaveTheme && !c.SaveTheme(),
                "Встроенная тема активна. Перезапись встроенной темы недоступна.");
            var summary = c.Design(StageScene.Summary);
            Check(summary.Layers.Any(l => l.Text == "ИТОГИ СЕССИИ") &&
                SummaryLayout.DisplayArea(summary.Layers.Single(l => l.Kind == "Number")) == SummaryLayout.DisplayArea(null),
                "Встроенные итоги имеют отдельный заголовок и полную область вывода.");
            var intro = c.GetLayers(StageScene.Intro)[0];
            var headline = intro with { Text = "Моя заставка" };
            c.SetLayer(StageScene.Intro, headline);
            var style = c.SharedStyle with { Background = Backdrop.Solid, Color = "#123456", Dim = .3 };
            c.SetStyle(StageScene.Draw, style);
            Check(c.ThemeEdited && Enum.GetValues<StageScene>().All(scene => c.GetStyle(scene) == style),
                "Изменения фона сразу применяются на всех сценах.");
            Check(c.Undo(StageScene.Intro) && c.GetLayers(StageScene.Intro)[0] == intro && c.SharedStyle == style &&
                c.Undo(StageScene.Intro, true) && c.GetLayers(StageScene.Intro)[0] == headline,
                "Отмена и повтор слоя другой сцены сохраняют текущий общий фон.");
            Check(c.Undo(StageScene.Draw) && c.SharedStyle.Background == Backdrop.Theme &&
                c.Undo(StageScene.Draw, true) && c.SharedStyle == style && c.GetLayers(StageScene.Intro)[0] == headline,
                "Отмена и повтор фона сохраняют слои другой сцены.");
            Check(c.SaveThemeAs("Первая") && !c.ThemeEdited && c.CanSaveTheme && c.CurrentThemeId != null, "Сохранить как создаёт личную тему.");
            saved = c.CurrentThemeId!.Value;
            Check(c.DuplicateTheme(saved, "Копия") && c.CurrentThemeId == saved &&
                  c.RenameTheme(saved, "Вечер") && !c.SaveThemeAs("вечер"), "Копирование и переименование сохраняют идентификатор. Имена уникальны.");
            c.SetStyle(StageScene.Summary, style with { Dim = .6 });
            Check(c.SaveTheme() && c.Themes.Single(t => t.Id == saved).Design.Style.Dim == .6, "Сохранить обновляет выбранную личную тему.");
            c.SetStyle(StageScene.Intro, style with { Dim = .8 });
            int writes = 0;
            c.Persisted += () => writes++;
            Check(c.Flush() && c.Flush() && writes == 1, "Persisted срабатывает после единственной записи изменённого черновика.");
        }
        using (var c = new AppearanceController(path))
        {
            Check(c.CurrentThemeId == saved && c.CurrentThemeName == "Вечер" && c.ThemeEdited && c.SharedStyle.Dim == .8,
                "После перезапуска восстановлены выбор и отдельный черновик.");
            Check(c.RevertTheme() && !c.ThemeEdited && c.SharedStyle.Dim == .6, "Восстановление возвращает сохранённый дизайн.");
            Check(c.DeleteTheme(saved) && c.CurrentThemeId == null && c.SharedStyle.Dim == .6,
                "Удаление личной темы сохраняет текущий черновик.");
        }

        string fail = Path.Combine(root, "ThemeWriteFailure");
        Directory.CreateDirectory(Path.Combine(fail, "appearance.json"));
        using (var c = new AppearanceController(fail))
        {
            Check(!c.SaveThemeAs("Повтор") && c.Themes.Count == 0 && c.CurrentThemeId == null, "Ошибка записи откатывает сохранение темы.");
            Directory.Delete(Path.Combine(fail, "appearance.json"));
            Check(c.SaveThemeAs("Повтор"), "Повторное сохранение работает после устранения ошибки.");
        }

        CheckGlobalThemes(root);
    }

    private static void CheckGlobalThemes(string root)
    {
        string library = Path.Combine(root, "GlobalThemes");
        string first = Path.Combine(root, "ProjectOne");
        string second = Path.Combine(root, "ProjectTwo");
        string source = Path.Combine(root, "sample-theme.png");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
            new byte[] { 10, 20, 30, 255 }, 4)));
        using (var output = File.Create(source)) png.Save(output);

        Guid id;
        string original;
        using (var c = new AppearanceController(first, libraryPath: library))
        {
            Check(c.Flush() && File.Exists(Path.Combine(first, "appearance.json")), "Первое сохранение чистого проекта создаёт файл оформления.");
            original = Wait(c.ImportAsync(source));
            var irrelevant = Wait(c.ImportAsync(source));
            c.SetStyle(c.SharedStyle with { Background = Backdrop.Image, File = original });
            Check(c.SaveThemeAs("Из библиотеки") && c.CanSaveTheme, "Глобальная тема сохранилась вместе с копией медиа.");
            id = c.CurrentThemeId!.Value;
            string published = c.Themes.Single().Design.Style.File!;
            Check(File.Exists(Path.Combine(first, original)) && File.Exists(Path.Combine(library, published)) &&
                c.ReferencedMedia().SequenceEqual([original]) && !c.ReferencedMedia().Contains(irrelevant),
                "Перечень указывает только на медиа текущего проекта.");
            c.SetStyle(c.SharedStyle with { Dim = .45 });
            Check(c.SaveTheme() && Directory.GetFiles(Path.Combine(library, "Media"), "*", SearchOption.AllDirectories).Length == 1,
                "Правка оформления не дублирует неизменённое видео или изображение.");
            c.SetStyle(c.SharedStyle with { Background = Backdrop.Theme, File = null });
            Check(c.Flush() && c.ReferencedMedia().SequenceEqual([original]), "Упаковка сохраняет фон автономного снимка для восстановления.");
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(first, "appearance.json")));
            Check(!json.RootElement.TryGetProperty("Themes", out _) && json.RootElement.GetProperty("Snapshot").GetProperty("Id").GetGuid() == id,
                "Файл проекта содержит автономный снимок, а библиотека хранится отдельно.");
        }

        using (var c = new AppearanceController(second, libraryPath: library))
        {
            Check(c.CurrentThemeId == null && c.Themes.Count == 1 && c.OpenSaved(id), "Новый проект открывает тему из глобальной библиотеки по выбору.");
            string imported = c.SharedStyle.File!;
            Check(File.Exists(Path.Combine(second, imported)) && c.ReferencedMedia().SequenceEqual([imported]),
                "При открытии темы проект получает собственную копию медиа.");
            Check(c.DeleteTheme(id) && !c.CanSaveTheme && c.CurrentThemeId == id && c.RevertTheme() && c.Flush(),
                "Удаление темы из библиотеки сохраняет автономное имя, Id и возможность восстановления.");
        }

        using var offline = new AppearanceController(first, libraryPath: Path.Combine(root, "OtherComputer"));
        Check(!offline.CanSaveTheme && offline.CurrentThemeId == id && offline.CurrentThemeName == "Из библиотеки" &&
            offline.ThemeEdited && offline.RevertTheme() && offline.SharedStyle.File == original,
            "Проект с чужого компьютера восстанавливает тему из своего снимка.");
        offline.SetStyle(offline.SharedStyle with { File = source });
        bool blocked = false;
        try { offline.ReferencedMedia(); }
        catch (InvalidDataException) { blocked = true; }
        Check(blocked, "Упаковка отклоняет абсолютный путь к медиа.");
        offline.RevertTheme();
    }
}
