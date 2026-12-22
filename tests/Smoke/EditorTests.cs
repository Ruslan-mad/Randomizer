using System.IO;
using System.Windows;
using System.Windows.Automation;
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
        var (width, height) = (window.Width, window.Height);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.UpdateLayout();
        foreach (var caption in new[] { "Заставка", "Розыгрыш", "Итоги", "Сохранить", "Сохранить как", "Мои темы" })
        {
            var button = Descendants<Button>(editor).Single(b => Equals(b.Content, caption));
            var bounds = button.TransformToAncestor(window).TransformBounds(new Rect(button.RenderSize));
            Check(button.IsVisible && bounds.Width > 35 && new Rect(window.RenderSize).Contains(bounds),
                $"При минимальном размере доступна кнопка «{caption}».");
        }
        window.Width = width;
        window.Height = height;
        window.UpdateLayout();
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
        if (videoPath != null)
        {
            string relative = Wait(c.ImportAsync(Path.GetFullPath(videoPath)));
            if (!Wait(c.PrepareVideo(StageScene.Draw, relative))) throw new InvalidOperationException(c.Error);
            var style = draw.Style with { File = relative, Background = Backdrop.Video, Dim = .35 };
            c.Apply(StageScene.Draw, draw with { Style = style });
            Press("Общий фон");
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
        CheckEditorThemes(c.DataPath);
    }

    private static void CheckEditorThemes(string root)
    {
        var path = Path.Combine(root, "ThemesEditor");
        Guid saved;
        using (var controller = new AppearanceController(path))
        {
            var editor = new AppearanceEditorControl(controller);
            var host = Host(editor, 1366, 715);
            try
            {
                Pump(75);
                PressAccessible("Неон");
                Check(controller.CurrentBuiltIn == SceneTheme.Neon && Enum.GetValues<StageScene>().All(
                    scene => controller.GetStyle(scene).Theme == SceneTheme.Neon), "Один выбор темы применяет оформление всех трёх сцен.");
                var headings = new Dictionary<StageScene, string>
                {
                    [StageScene.Intro] = "Добро пожаловать",
                    [StageScene.Draw] = "Розыгрыш призов",
                    [StageScene.Summary] = "Победители вечера"
                };
                foreach (var (scene, label) in new[]
                {
                    (StageScene.Intro, "Заставка"), (StageScene.Draw, "Розыгрыш"), (StageScene.Summary, "Итоги")
                })
                {
                    Press(label);
                    Click(Descendants<Button>(editor).Single(b => b.IsVisible && b.Content is string title &&
                        title.EndsWith("Заголовок", StringComparison.Ordinal)));
                    Descendants<TextBox>(editor).Single(t => t.AcceptsReturn).Text = headings[scene];
                }
                Check(headings.All(pair => controller.GetLayers(pair.Key).Any(layer => layer.Text == pair.Value)),
                    "Три вкладки независимо редактируют надписи.");
                Save(Render(editor, 1366, 715), "themes-editor-summary");

                Press("Настроить общий фон");
                Press("Цвет");
                Check(Enum.GetValues<StageScene>().All(scene => controller.GetStyle(scene).Background == Backdrop.Solid),
                    "Редактирование общего фона с вкладки итогов меняет все три сцены.");
                PressAccessible("Праздник");
                Press("Отмена");
                Check(controller.CurrentBuiltIn == SceneTheme.Neon && controller.ThemeEdited &&
                    controller.GetLayers(StageScene.Summary).Any(layer => layer.Text == headings[StageScene.Summary]),
                    "Отмена смены темы сохраняет черновик.");

                Press("Сохранить");
                NameAndSave("Вечер");
                saved = controller.CurrentThemeId ?? throw new InvalidOperationException("Тема не активна.");
                Check(controller.Themes.Count == 1 && !controller.ThemeEdited, "Сохранение встроенной темы создаёт именованную копию.");
                Press("Градиент");
                Press("Сохранить");
                Check(controller.Themes.Count == 1 && controller.CurrentThemeId == saved &&
                    controller.Themes.Single().Design.Style.Background == Backdrop.Gradient,
                    "Сохранить обновляет текущую тему без дубля.");
                Press("Сохранить как");
                NameAndSave("Выезд");
                Check(controller.Themes.Count == 2 && controller.CurrentThemeId != saved,
                    "Сохранить как создаёт новую активную тему.");

                Press("Мои темы");
                Check(new[] { "Переименовать", "Копировать", "Удалить" }.All(title =>
                    Descendants<Button>(editor).Any(button => button.IsVisible && Equals(button.ToolTip, title) &&
                        button.Content is TextBlock && AutomationProperties.GetName(button).StartsWith(title, StringComparison.Ordinal))),
                    "В списке тем служебные действия имеют значки, подсказки и доступные имена.");
                PressAccessible("Переименовать тему «Выезд»");
                NameAndSave("Выездной розыгрыш");
                PressAccessible("Копировать тему «Вечер»");
                NameAndSave("Вечер — копия");
                Check(controller.Themes.Count == 3 && controller.Themes.Any(t => t.Name == "Выездной розыгрыш"),
                    "Мои темы переименовывают и копируют вручную.");
                Save(Render(editor, 1366, 715), "themes-library");
                PressAccessible("Удалить тему «Вечер — копия»");
                Press("Отмена");
                Check(controller.Themes.Count == 3, "Отмена закрывает подтверждение удаления без изменений.");
                PressAccessible("Удалить тему «Вечер — копия»");
                Press("Удалить тему");
                PressAccessible("Применить тему «Вечер»");
                Check(controller.CurrentThemeId == saved && controller.Themes.Count == 2 &&
                    headings.All(pair => controller.GetLayers(pair.Key).Any(layer => layer.Text == pair.Value)),
                    "Выбор сохранённой темы загружает весь комплект сцен.");

                Press("Итоги");
                Click(Descendants<Button>(editor).Single(b => b.IsVisible && b.Content is string title &&
                    title.EndsWith("Заголовок", StringComparison.Ordinal)));
                Descendants<TextBox>(editor).Single(t => t.AcceptsReturn).Text = "Черновик итогов";
                PressAccessible("Праздник");
                Press("Перейти без сохранения");
                Check(controller.CurrentBuiltIn == SceneTheme.Party && controller.Themes.Single(t => t.Id == saved)
                    .Design.Summary.Any(layer => layer.Text == headings[StageScene.Summary]),
                    "Смена темы без сохранения не меняет именованную версию.");
                Press("Мои темы");
                PressAccessible("Применить тему «Вечер»");
                Click(Descendants<Button>(editor).Single(b => b.IsVisible && b.Content is string title &&
                    title.EndsWith("Заголовок", StringComparison.Ordinal)));
                Descendants<TextBox>(editor).Single(t => t.AcceptsReturn).Text = "Черновик восстановится";
                Check(controller.Flush(), "Черновик трёхэкранной темы записан.");
            }
            finally { host.Close(); }

            void Press(string caption) => Click(Descendants<Button>(editor).Single(b => b.IsVisible && Equals(b.Content, caption)));
            void PressAccessible(string name) =>
                Click(Descendants<Button>(editor).Single(b => b.IsVisible && AutomationProperties.GetName(b) == name));
            void NameAndSave(string name)
            {
                Descendants<TextBox>(editor).Single(t => t.IsEnabled && AutomationProperties.GetName(t) == "Название темы").Text = name;
                Press("Сохранить тему");
            }
        }
        using var reopened = new AppearanceController(path);
        Check(reopened.CurrentThemeId == saved && reopened.ThemeEdited &&
            reopened.GetLayers(StageScene.Summary).Any(layer => layer.Text == "Черновик восстановится"),
            "После перезапуска восстановлен черновик активной темы.");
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
