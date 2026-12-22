using System.IO;
using System.Text.Json;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckLegacyLayerIds(string root)
    {
        static bool Unique(SceneDesign design) => design.Layers.Select(x => x.Id).Distinct().Count() == design.Layers.Length;
        foreach (var theme in Enum.GetValues<SceneTheme>())
        {
            string folder = Path.Combine(root, $"Legacy-{theme}");
            Directory.CreateDirectory(folder);
            var intro = SceneDesign.BuiltIn(StageScene.Intro, theme);
            var draw = SceneDesign.BuiltIn(StageScene.Draw, theme);
            Check(Unique(intro) && Unique(draw), $"{theme}: новые сцены имеют независимые слои.");
            var subtitle = intro.Layers[0];
            var original = intro.Layers[1];
            var edited = original with { X = 895, Y = 530, Color = "#EFBD90", Italic = true };
            var logo = intro.Layers[2];
            var damaged = intro with { Layers = [edited, original, logo] };
            var oldDraw = draw with { Layers = [draw.Layers[0], draw.Layers[1] with { Id = draw.Layers[0].Id }] };
            var ordinary = intro with { Layers = [subtitle with { Id = original.Id }, original, logo] };
            var renamed = edited with { Text = "Мой вечер" };
            var custom = original with { Text = "Другой текст", Bold = false };
            var templates = new[] {
                new SceneTemplate(Guid.NewGuid(), "Обычная", StageScene.Intro, ordinary),
                new SceneTemplate(Guid.NewGuid(), "Пользовательская", StageScene.Intro, intro with { Layers = [renamed, custom, logo] }),
                new SceneTemplate(Guid.NewGuid(), "После перемещения", StageScene.Intro, damaged)
            };
            var json = JsonSerializer.Serialize(new { Draw = oldDraw, Intro = damaged, Templates = templates, NudgeStep = 1 });
            var path = Path.Combine(folder, "appearance.json");
            File.WriteAllText(path, json);
            StageLayer normalizedSubtitle;
            using (var c = new AppearanceController(folder))
            {
                var fixedScene = c.Design(StageScene.Intro);
                normalizedSubtitle = fixedScene.Layers[0];
                Check(Unique(fixedScene) && normalizedSubtitle == (subtitle with { Id = normalizedSubtitle.Id }) &&
                    fixedScene.Layers[1] == edited && fixedScene.Layers[2] == logo, $"{theme}: восстановлен подзаголовок, перемещение и стиль сохранены.");
                Check(Unique(c.Design(StageScene.Draw)) && c.Themes.All(t => Unique(t.Design.Scene(StageScene.Intro))), $"{theme}: исправлены ID розыгрыша и шаблонов.");
                var normal = c.Themes[0].Design.Intro;
                var both = c.Themes[1].Design.Intro;
                Check(normal[0] == (subtitle with { Id = normal[0].Id }) && normal[1] == (original with { Id = normal[1].Id }) &&
                    both[0] == renamed && both[1] == (custom with { Id = both[1].Id }), "Обычная пара и оба пользовательских текста сохранены полностью.");
                c.SetLayer(StageScene.Intro, edited with { X = 914 });
                Check(c.GetLayers(StageScene.Intro)[0] == normalizedSubtitle && c.Undo(StageScene.Intro) &&
                    c.Design(StageScene.Intro) == fixedScene && c.Undo(StageScene.Intro, true), "Перемещение, отмена и повтор затрагивают только заголовок.");
                var beforeApply = c.Design(StageScene.Intro);
                c.Apply(StageScene.Intro, intro with { Layers = [original, renamed, logo] });
                var reversed = c.GetLayers(StageScene.Intro);
                Check(reversed[0].Name == "Подзаголовок" && reversed[1] == renamed && c.Undo(StageScene.Intro) &&
                    c.Design(StageScene.Intro) == beforeApply, "Apply восстанавливает пару и при обратном порядке.");
                Check(c.Flush() && File.ReadAllText(path + ".bak") == json, "Штатное сохранение оставляет исходную копию.");
                if (theme == SceneTheme.Premium)
                {
                    c.Frame.ShowIntro = true;
                    Save(Render(new SceneControl(c), 1920, 1080), "repaired-intro");
                }
            }
            using (var again = new AppearanceController(folder))
                Check(again.GetLayers(StageScene.Intro)[0] == normalizedSubtitle && again.GetLayers(StageScene.Intro)[1].X == 914,
                    "Повторное открытие сохраняет ID и независимое положение заголовка.");
            File.WriteAllText(path, "{");
            using var recovery = new AppearanceController(folder);
            Check(recovery.RecoveryAvailable, "Доступно восстановление старого файла .bak.");
            recovery.RestoreBackup();
            Check(Unique(recovery.Design(StageScene.Intro)) && recovery.GetLayers(StageScene.Intro)[0].Name == "Подзаголовок" &&
                recovery.GetLayers(StageScene.Intro)[1] == edited && recovery.Themes.All(t => Unique(t.Design.Scene(StageScene.Intro))),
                "Восстановление из .bak исправляет сцену и шаблоны.");

            var priorSubtitle = subtitle with { Id = original.Id, Text = "Гала-концерт", Y = 711, Italic = true };
            var priorScene = intro with { Layers = [priorSubtitle, original, logo] };
            var priorTemplates = new[] { templates[2] with { Design = priorScene } };
            var priorJson = JsonSerializer.Serialize(new { Draw = oldDraw, Intro = priorScene, Templates = priorTemplates, NudgeStep = 1 });
            var priorFolder = Directory.CreateDirectory(Path.Combine(folder, "prior")).FullName;
            var priorPath = Path.Combine(priorFolder, "appearance.json");
            File.WriteAllText(priorPath, json);
            File.WriteAllText(priorPath + ".bak", priorJson);
            using var fromPrior = new AppearanceController(priorFolder);
            var recovered = fromPrior.GetLayers(StageScene.Intro)[0];
            Check(recovered == (priorSubtitle with { Id = recovered.Id }) &&
                fromPrior.Themes[2].Design.Intro[0].Text == priorSubtitle.Text &&
                fromPrior.Themes[0].Design.Intro[0].Text == subtitle.Text &&
                fromPrior.Flush() && File.ReadAllText(priorPath + ".bak") == priorJson,
                "Однозначная копия возвращает пользовательский подзаголовок и сохраняется без перезаписи.");
        }
    }
}
