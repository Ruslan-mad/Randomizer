using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Randomizer.Stage;

namespace Smoke;

internal static partial class Program
{
    private static void CheckEditor(string? videoPath)
    {
        var c = Preview.Controller;
        var editor = (AppearanceEditorControl)Field<ContentControl>("EditorPage").Content;
        var draw = c.Design(StageScene.Draw);
        var intro = c.Design(StageScene.Intro);
        void Press(string caption) => Click(Descendants<Button>(editor).Single(b =>
            b.Content is string text && text.Trim().EndsWith(caption, StringComparison.Ordinal)));
        void Icon(string tip) => Click(Descendants<Button>(editor).Single(b => b.ToolTip as string == tip));
        Press("Заставка");
        Press("Заголовок");
        Check(c.Design(StageScene.Intro) == intro, "Выбор заголовка заставки сохраняет подзаголовок.");
        Capture("12-intro-editor");
        var fillMode = Descendants<ComboBox>(editor).Single(box => box.Items.Contains("Золото"));
        fillMode.SelectedIndex = 1;
        var beforeColor = c.Design(StageScene.Intro);
        var titleId = beforeColor.Layers.Single(l => l.Name == "Заголовок").Id;
        string TitleColor() => c.GetLayers(StageScene.Intro).Single(l => l.Id == titleId).Color;
        var colorButton = Descendants<Button>(editor).First(b => Equals(b.ToolTip, "Выбрать цвет"));
        Click(colorButton);
        Click(Descendants<Button>(editor).Single(b => Equals(b.ToolTip, "Бирюзовый")));
        Check(TitleColor() == "#31CFE7", "Образец палитры меняет цвет заголовка.");
        var hex = Descendants<TextBox>(editor).Single(t => Equals(t.ToolTip, "Цвет в формате #RRGGBB"));
        hex.Text = "#116688";
        hex.Text = "#41BFCE";
        Check(TitleColor() == "#41BFCE", "Редактор применил точный цвет.");
        Capture("12a-color-palette");
        Click(Descendants<Button>(editor).Single(b => Equals(b.Content, "Готово")));
        Check(TitleColor() == "#41BFCE" && !Descendants<TextBox>(editor).Any(t => Equals(t.ToolTip, "Цвет в формате #RRGGBB")),
            "Закрытие палитры сохраняет выбранный цвет.");
        Icon("Отменить • Ctrl+Z");
        Check(TitleColor() == "#31CFE7", "Одна отмена возвращает цвет до редактирования HEX.");
        Icon("Отменить • Ctrl+Z");
        Check(c.Design(StageScene.Intro) == beforeColor, "Выбор образца отменяется одним действием.");
        Click(Descendants<Button>(editor).First(b => Equals(b.ToolTip, "Выбрать цвет")));
        var field = Descendants<Grid>(editor).Single(g => Equals(g.ToolTip, "Насыщенность и яркость"));
        // Mirror the off-screen field to simulate pointer travel without moving the system cursor.
        field.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
        var startColor = TitleColor();
        field.RenderTransform = new ScaleTransform(-1, -1);
        field.UpdateLayout();
        field.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 1) { RoutedEvent = Mouse.MouseMoveEvent });
        field.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 2, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
        field.RenderTransform = Transform.Identity;
        Check(TitleColor() != startColor && startColor != beforeColor.Layers.Single(l => l.Id == titleId).Color,
            "Нажатие и перетаскивание маркера меняют цвет в реальном времени.");
        Icon("Отменить • Ctrl+Z");
        Check(c.Design(StageScene.Intro) == beforeColor, "Одно перетаскивание цвета отменяется одним действием.");
        Icon("Отменить • Ctrl+Z");
        Check(c.Design(StageScene.Intro) == intro, "Исходная заливка восстановлена.");
        Check(!Frame.ShowIntro, "Выбор заставки в редакторе не меняет эфир.");
        Press("Розыгрыш");
        Press("Заголовок");
        var themeCards = Descendants<UniformGrid>(editor).Single(grid =>
            grid.Rows == 1 && grid.Columns == 4 && Descendants<SceneControl>(grid).Count() == 4);
        Capture("13-text-editor");
        var heading = Descendants<TextBox>(editor).Single(t => t.AcceptsReturn);
        heading.Text = "Мой розыгрыш";
        Check(c.GetLayers(StageScene.Draw).Any(l => l.Text == heading.Text), "Редактор передаёт правку заголовка в сцену.");
        Icon("Отменить • Ctrl+Z");
        Check(c.Design(StageScene.Draw) == draw, "Кнопка отмены восстановила сцену.");
        Check(Descendants<UniformGrid>(editor).Contains(themeCards), "Отмена правки текста сохраняет карточки той же темы.");
        Press("Сохранить шаблон");
        Press("Сохранить");
        Check(c.Templates.Count == 1, "Шаблон создан в менеджере.");
        Icon("Дублировать");
        Press("Сохранить");
        Check(c.Templates.Count == 2, "Создана копия шаблона.");
        Capture("14-templates");
        Click(Descendants<Button>(editor).First(b => b.ToolTip as string == "Переименовать"));
        Descendants<TextBox>(editor).Single().Text = "Праздничный вечер";
        Press("Сохранить");
        Check(c.Templates[0].Name == "Праздничный вечер", "Шаблон переименован.");
        while (c.Templates.Count > 0)
        {
            Click(Descendants<Button>(editor).First(b => b.ToolTip as string == "Удалить"));
            Press("Удалить");
        }
        Check(c.Templates.Count == 0, "Пользовательские шаблоны удалены.");
        Press("К редактору");
        if (videoPath != null)
        {
            string relative = Wait(c.ImportAsync(Path.GetFullPath(videoPath)));
            if (!Wait(c.PrepareVideo(StageScene.Draw, relative))) throw new InvalidOperationException(c.Error);
            var style = draw.Style with { File = relative, Background = Backdrop.Video, Dim = .35 };
            c.Apply(StageScene.Draw, draw with { Style = style });
            Press("Фон");
            Pump(380);
            Capture("11-video-editor");
            Press("Пауза");
            Check(c.Paused(style), "Пауза в редакторе управляет общим плеером.");
            Icon("Отменить • Ctrl+Z");
        }
        Check(c.Design(StageScene.Draw) == draw && c.Design(StageScene.Intro) == intro &&
              Frame.Numbers.Count == 0, "Редактор вернул обе сцены без запуска тиража.");
        CheckAppearanceRecovery(c.DataPath);
        CheckLegacyLayerIds(c.DataPath);
    }

    private static void CheckAppearanceRecovery(string root)
    {
        var source = Path.Combine(root, "Первое оформление");
        var moved = Path.Combine(root, "Перенос оформления");
        string logo;
        using (var controller = new AppearanceController(source))
        {
            logo = Wait(controller.ImportAsync(Path.Combine(screens, "07-editor.png")));
            var layer = new StageLayer(Guid.NewGuid(), "Логотип", "Logo", logo, 958, 258, 240, 135);
            controller.SetLayer(StageScene.Intro, layer);
            Check(controller.Flush(), "Оформление с логотипом сохранено.");
            controller.NudgeStep = 12;
            Check(controller.Flush(), "Обновление не уничтожило предыдущую копию оформления.");
        }
        Directory.Move(source, moved);
        using (var restored = new AppearanceController(moved))
        {
            Check(!Path.IsPathRooted(logo) && restored.Image(logo).PixelWidth > 100 && restored.Error == null &&
                restored.GetLayers(StageScene.Intro).Last().Text == logo && restored.NudgeStep == 12,
                "Сцена, логотип и шаг стрелок доступны после перемещения Data.");
        }
        string settings = Path.Combine(moved, "appearance.json");
        string backup = File.ReadAllText(settings + ".bak");
        File.WriteAllText(settings, "{");
        using (var repair = new AppearanceController(moved))
        {
            Check(repair.RecoveryAvailable && repair.Error != null && File.ReadAllText(settings) == "{",
                "Повреждённые настройки оформления сохранены до решения о восстановлении.");
            repair.RestoreBackup();
            Check(repair.Error == null && repair.GetLayers(StageScene.Intro).Last().Text == logo &&
                File.ReadAllText(settings + ".bak") == backup &&
                File.ReadAllText(Directory.GetFiles(moved, "*.corrupt").Single()) == "{",
                "Восстановлены сцены. Исходный файл и рабочая копия сохранены.");
        }
    }
}
