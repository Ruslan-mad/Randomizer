using System.IO;
using System.Windows;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckSceneInvalidation(string root)
    {
        using var controller = new AppearanceController(Path.Combine(root, "Invalidation"));
        var live = new SceneControl(controller);
        var sample = new SceneControl(controller) { Editing = StageScene.Intro };
        var tv = Host(live, 320, 180);
        var editor = Host(sample, 320, 180);
        try
        {
            Pump(75);
            Check(live.IsArrangeValid && sample.IsArrangeValid, "Эфир и редактор отрисовали начальные кадры.");
            void Edit(StageScene scene, SceneTheme theme)
            {
                var layout = SceneDesign.BuiltIn(scene, theme);
                controller.Apply(scene, layout with { Style = controller.SharedStyle });
            }
            Edit(StageScene.Draw, SceneTheme.Minimal);
            Check(!live.IsArrangeValid && sample.IsArrangeValid, "Смена слоёв розыгрыша обновляет эфир без обновления редактора заставки.");
            Pump(60);
            Edit(StageScene.Intro, SceneTheme.Party);
            Check(live.IsArrangeValid && !sample.IsArrangeValid, "Смена слоёв заставки обновляет редактор без обновления эфира розыгрыша.");
            Pump(60);
            controller.SetStyle(StageScene.Intro, controller.SharedStyle with { Dim = .2 });
            Check(!live.IsArrangeValid && !sample.IsArrangeValid, "Общий фон обновляет эфир и редактор.");
            Pump(60);
            controller.Frame.Count = 5;
            Check(!live.IsArrangeValid && sample.IsArrangeValid, "Число победителей обновляет эфир. В редакторе фиксированный пример.");
            Pump(60);
            sample.Visibility = Visibility.Hidden;
            Pump(60);
            Edit(StageScene.Intro, SceneTheme.Minimal);
            Check(live.IsArrangeValid && sample.IsArrangeValid, "Скрытый редактор пропускает перерисовку.");
            sample.Visibility = Visibility.Visible;
            Check(!sample.IsArrangeValid, "При показе редактор сразу запрашивает актуальный кадр.");
            controller.Frame.ShowIntro = true;
            Pump(60);
            Edit(StageScene.Draw, SceneTheme.Party);
            Check(live.IsArrangeValid && sample.IsArrangeValid, "Изменения розыгрыша пропускаются при показе заставки.");
            Edit(StageScene.Intro, SceneTheme.Premium);
            Check(!live.IsArrangeValid && !sample.IsArrangeValid, "Изменения общей заставки видны в эфире и редакторе.");
            Pump(60);
            controller.Frame.Blackout = true;
            Pump(60);
            Edit(StageScene.Intro, SceneTheme.Minimal);
            Check(live.IsArrangeValid && !sample.IsArrangeValid, "Правка заставки обновляет редактор при чёрном экране.");
            controller.Frame.Blackout = false;
            Check(!live.IsArrangeValid, "Снятие чёрного экрана сразу запрашивает свежий кадр эфира.");
        }
        finally
        {
            tv.Close();
            editor.Close();
        }
    }
}
