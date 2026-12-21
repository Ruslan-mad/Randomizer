using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Randomizer.Stage;

public sealed partial class AppearanceEditorControl
{
    partial void AddTemplateCommands(DockPanel panel)
    {
        var controls = Row(Button("Все шаблоны", () => Templates()),
            Button("＋   Сохранить шаблон", () => Templates(true)));
        controls.HorizontalAlignment = HorizontalAlignment.Right;
        panel.Children.Add(controls);
    }

    private void Templates(bool create = false)
    {
        var layout = new DockPanel { Margin = new(23, 16, 23, 20) };
        var top = new DockPanel { Height = 42, Margin = new(0, 0, 0, 12) };
        Place(top, Button("←   К редактору", () => { Content = _main; ShowDesign(); }), Dock.Left);
        Place(top, Button("＋   Создать шаблон", () => Templates(true), true), Dock.Right);
        top.Children.Add(Label("    Шаблоны    /    " + (_scene == StageScene.Draw ? "Розыгрыш" : "Заставка"), 23));
        Place(layout, top, Dock.Top);
        var prompt = new StackPanel();
        Place(layout, prompt, Dock.Top);
        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(Label("Встроенные темы", 22));
        var cards = ThemeCards();
        cards.Margin = new(0, 15, 0, 6);
        body.Children.Add(cards);
        body.Children.Add(Rule());
        body.Children.Add(Label("Мои шаблоны", 22));
        var mine = new UniformGrid { Columns = 4, Margin = new(0, 15, 0, 0) };
        var message = Label("", 16);
        message.Foreground = StageArt.Ink("#FFB814");
        message.TextWrapping = TextWrapping.Wrap;

        void Edit(SceneTemplate? item = null, bool duplicate = false, bool delete = false)
        {
            var name = new TextBox { Text = item == null ? "Мой шаблон" : item.Name + (duplicate ? " — копия" : ""),
                Width = 325, MaxLength = 55, Margin = new(14, 0, 14, 0), IsReadOnly = delete };
            void Confirm()
            {
                if (string.IsNullOrWhiteSpace(name.Text)) { name.Focus(); return; }
                if (item == null || duplicate) _controller.SaveTemplate(_scene, name.Text, item);
                else _controller.UpdateTemplate(item, delete ? null : name.Text);
                Templates();
            }
            name.KeyDown += (_, e) => { if (e.Key == Key.Enter && !delete) { e.Handled = true; Confirm(); } };
            var edit = Row(Label(delete ? "Удалить шаблон?" : "Название"), name,
                Button(delete ? "Удалить" : "Сохранить", Confirm, !delete), Button("Отмена", () => Templates()));
            edit.Margin = new(0, 3, 0, 15);
            prompt.Children.Clear();
            prompt.Children.Add(edit);
            if (!delete) { name.Loaded += (_, _) => { name.Focus(); name.SelectAll(); }; }
        }

        foreach (var t in _controller.Templates.Where(t => t.Scene == _scene))
        {
            var tile = new StackPanel { Margin = new(0, 0, 0, 20) };
            tile.Children.Add(Card(t.Design, t.Name, async () =>
            {
                try
                {
                    _controller.ValidateImages(t.Design);
                    if (t.Design.Style is { Background: Backdrop.Video, File: { } path } &&
                        !await _controller.PrepareVideo(t.Scene, path))
                    {
                        message.Text = _controller.Error ?? "Видео недоступно.";
                        return;
                    }
                    _controller.Apply(t.Scene, t.Design);
                    _selected = t.Design.Layers.LastOrDefault()?.Id;
                    Content = _main;
                    ShowDesign();
                }
                catch (Exception ex) { message.Text = "Не удалось открыть шаблон. " + ex.Message; }
            }));
            var actions = Row(Glyph("\uE70F", "Переименовать", () => Edit(t)),
                Glyph("\uE8C8", "Дублировать", () => Edit(t, true)),
                Glyph("\uE74D", "Удалить", () => Edit(t, delete: true)));
            actions.HorizontalAlignment = HorizontalAlignment.Center;
            actions.Height = 36;
            actions.Margin = new(0, 6, 0, 0);
            tile.Children.Add(actions);
            mine.Children.Add(tile);
        }
        if (mine.Children.Count == 0)
        {
            var hint = Label("Сохраните текущее оформление, чтобы использовать его снова.");
            hint.Margin = new(0, 15, 0, 0);
            body.Children.Add(hint);
        }
        else body.Children.Add(mine);
        prompt.Children.Add(message);
        Content = layout;
        if (create) Edit();
    }
}
