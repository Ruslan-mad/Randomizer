using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Randomizer.Stage;

public sealed partial class AppearanceEditorControl
{
    private readonly Dictionary<SceneTheme, Button> _themeCards = [];
    private readonly TextBlock _themeName = Label("", 23), _themeStatus = Label("", 15);
    private readonly StackPanel _themeActions = new() { Orientation = Orientation.Horizontal };
    private readonly Button _saveTheme;

    private FrameworkElement ThemeHeader()
    {
        var title = new StackPanel();
        title.Children.Add(_themeName);
        title.Children.Add(_themeStatus);
        _themeStatus.Foreground = StageArt.Ink("#ACB1B6");
        var header = new DockPanel { Margin = new(18, 8, 18, 7) };
        _themeActions.VerticalAlignment = VerticalAlignment.Center;
        _themeActions.Children.Add(_saveTheme);
        _themeActions.Children.Add(Button("Сохранить как", () =>
            NameTheme("Сохранить тему как", $"{_controller.CurrentThemeName} — копия", _controller.SaveThemeAs,
                _body.Content == _main ? null : ShowMyThemes)));
        _themeActions.Children.Add(Button("Мои темы", ShowMyThemes));
        Place(header, _themeActions, Dock.Right);
        header.Children.Add(title);
        return new Border { Background = StageArt.Ink("#222628"), BorderBrush = Line,
            BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
    }

    private void UpdateThemeHeader()
    {
        var name = _controller.CurrentThemeName;
        var status = _controller.ThemeEdited ? "Черновик • автосохранение"
            : _controller.CurrentThemeId != null ? "Моя тема" : "Встроенная тема";
        if (_themeName.Text != name)
        {
            _themeName.Text = name;
            _themeName.ToolTip = name;
        }
        if (_themeStatus.Text != status) _themeStatus.Text = status;
        _saveTheme.IsEnabled = _controller.ThemeEdited || !_controller.CanSaveTheme;
        foreach (var (theme, button) in _themeCards)
        {
            bool selected = _controller.CurrentBuiltIn == theme;
            var border = selected ? Accent : Line;
            if (button.BorderBrush == border) continue;
            button.BorderBrush = border;
            button.BorderThickness = new Thickness(selected ? 2 : 1);
            AutomationProperties.SetItemStatus(button, selected ? "Текущая тема" : "");
        }
    }

    private void SetPrompt(FrameworkElement? content)
    {
        _prompt.Content = content;
        _body.IsEnabled = _themeActions.IsEnabled = content == null;
    }

    private void NameTheme(string title, string initial, Func<string, bool> save, Action? after = null)
    {
        var name = new TextBox { Text = initial, Width = 270, MaxLength = 55, Margin = new(10, 0, 10, 0) };
        AutomationProperties.SetName(name, "Название темы");
        var confirm = Button("Сохранить тему", Save, true);
        confirm.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        name.TextChanged += (_, _) => confirm.IsEnabled = !string.IsNullOrWhiteSpace(name.Text);
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Save();
        };
        name.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        ShowPrompt(Row(Label(title), name, confirm, Button("Отмена", () => SetPrompt(null))));

        void Save()
        {
            if (string.IsNullOrWhiteSpace(name.Text) || !save(name.Text.Trim())) return;
            SetPrompt(null);
            after?.Invoke();
        }
    }

    private void ShowPrompt(StackPanel content)
    {
        content.Margin = new(18, 9, 18, 9);
        SetPrompt(new Border { Background = StageArt.Ink("#263D37"), Child = content });
    }

    private void SaveCurrentTheme(Action? after = null)
    {
        if (!_controller.CanSaveTheme)
        {
            NameTheme("Название новой темы", $"{_controller.CurrentThemeName} — моя тема", _controller.SaveThemeAs, after);
            return;
        }
        if (_controller.SaveTheme())
        {
            SetPrompt(null);
            after?.Invoke();
        }
    }

    private void SwitchTheme(Func<bool> open)
    {
        if (!_controller.ThemeEdited)
        {
            Open();
            return;
        }
        ShowPrompt(Row(Label("Сохранить правки перед сменой темы?"),
            Button("Сохранить правки", () => SaveCurrentTheme(Open), true),
            Button("Перейти без сохранения", Open), Button("Отмена", () => SetPrompt(null))));

        void Open()
        {
            if (!open()) return;
            SetPrompt(null);
            _selected = Design.Layers.LastOrDefault()?.Id;
            ShowEditor();
        }
    }

    private void ShowEditor()
    {
        _body.Content = _main;
        ShowDesign();
    }

    private void ShowMyThemes()
    {
        var layout = new DockPanel { Margin = new(23, 16, 23, 16) };
        var heading = new DockPanel { Margin = new(0, 0, 0, 15) };
        Place(heading, Button("К редактору", ShowEditor), Dock.Right);
        heading.Children.Add(Label("Мои темы", 25));
        Place(layout, heading, Dock.Top);
        var list = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (_controller.Themes.Count == 0)
            list.Children.Add(Label("Сохраните оформление, чтобы добавить сюда свою тему."));
        foreach (var theme in _controller.Themes)
        {
            var row = new DockPanel { Margin = new(14, 8, 7, 8) };
            bool active = theme.Id == _controller.CurrentThemeId;
            var open = Button(active ? "Редактировать" : "Применить", () =>
            {
                if (active) ShowEditor();
                else SwitchTheme(() => _controller.OpenSaved(theme.Id));
            }, active);
            open.MinWidth = 136;
            AutomationProperties.SetName(open, $"{open.Content} тему «{theme.Name}»");
            var rename = Icon("\uE70F", "Переименовать", () =>
                NameTheme("Новое название", theme.Name, name => _controller.RenameTheme(theme.Id, name), ShowMyThemes));
            var duplicate = Icon("\uE8C8", "Копировать", () =>
                NameTheme("Название копии", $"{theme.Name} — копия", name => _controller.DuplicateTheme(theme.Id, name), ShowMyThemes));
            var delete = Icon("\uE74D", "Удалить", () =>
            {
                var question = Label($"Удалить тему «{theme.Name}»?");
                question.MaxWidth = 750;
                question.ToolTip = question.Text;
                ShowPrompt(Row(question, Button("Удалить тему", () =>
                {
                    if (!_controller.DeleteTheme(theme.Id)) return;
                    SetPrompt(null);
                    ShowMyThemes();
                }), Button("Отмена", () => SetPrompt(null))));
            });
            Place(row, Row(open, rename, duplicate, delete), Dock.Right);
            var title = Label(theme.Name, 19);
            title.ToolTip = theme.Name;
            row.Children.Add(title);
            list.Children.Add(new Border { Child = row, BorderBrush = active ? Accent : Line,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Margin = new(0, 0, 0, 8) });

            Button Icon(string glyph, string caption, Action action)
            {
                var button = Glyph(glyph, caption, action, bare: true);
                button.Width = 42;
                button.Height = 36;
                AutomationProperties.SetName(button, $"{caption} тему «{theme.Name}»");
                return button;
            }
        }
        _body.Content = layout;
    }
}
