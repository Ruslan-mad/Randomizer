using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using static Randomizer.Stage.StageArt;

namespace Randomizer.Stage;

public sealed partial class AppearanceEditorControl : UserControl
{
    private readonly AppearanceController _controller;
    private readonly SceneControl _preview;
    private StageScene _scene;
    private Guid? _selected;
    private SceneDesign Design => _controller.Design(_scene);
    private StageLayer? Selected => Design.Layers.FirstOrDefault(x => x.Id == _selected);
    private static readonly Brush Accent = Ink("#38F3B1"), Line = Ink("#464D50"), Paper = Ink("#1A1D20");
    private readonly TextBlock _error = new() { Foreground = Ink("#FFB814"), TextWrapping = TextWrapping.Wrap, FontSize = 15 };
    private readonly Grid _main = new();
    private readonly ContentControl _body = new(), _prompt = new();
    private readonly StackPanel _layers = new(), _props = new(), _bar = new(), _cards = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid _stage = new() { Width = 1920, Height = 1080, Background = Brushes.Black };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Window? _window;
    private StageScene? _thumbnailScene;

    public AppearanceEditorControl(AppearanceController controller)
    {
        _controller = controller;
        _saveTheme = Button("Сохранить", () => SaveCurrentTheme(_body.Content == _main ? null : ShowMyThemes), true);
        _preview = new SceneControl(controller) { Editing = _scene };
        _stage.Children.Add(_preview);
        _selected = Design.Layers.LastOrDefault()?.Id;
        FontSize = 17;
        Background = Paper;
        Foreground = Ink("#F1F2F4");
        Focusable = true;
        var layout = new DockPanel();
        Content = layout;
        Place(layout, ThemeHeader(), Dock.Top);
        _error.Margin = new(18, 5, 18, 4);
        Place(layout, _error, Dock.Top);
        _prompt.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Place(layout, _prompt, Dock.Top);
        _body.Content = _main;
        _body.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _body.VerticalContentAlignment = VerticalAlignment.Stretch;
        layout.Children.Add(_body);
        _main.ColumnDefinitions.Add(new());
        _main.ColumnDefinitions.Add(new() { Width = new GridLength(370) });
        var left = new DockPanel { Margin = new(18, 12, 16, 13) };
        _main.Children.Add(left);
        Place(left, _bar, Dock.Top);
        Place(left, _cards, Dock.Bottom);
        var pattern = new DrawingGroup();
        using (var ctx = pattern.Open())
        {
            ctx.DrawRectangle(Ink("#222629"), null, new(0, 0, 13, 13));
            ctx.DrawEllipse(Ink("#505659"), null, new(6, 6), 1, 1);
        }
        left.Children.Add(new Border { Background = new DrawingBrush(pattern) { TileMode = TileMode.Tile,
            Viewport = new(0, 0, 13, 13), ViewportUnits = BrushMappingMode.Absolute },
            BorderBrush = Line, BorderThickness = new(1), CornerRadius = new(6),
            Child = new Viewbox { Child = _stage, Stretch = Stretch.Uniform } });
        var side = new DockPanel { Margin = new(16, 12, 16, 12) };
        var right = new Border { Child = side, BorderBrush = Line, BorderThickness = new(1, 0, 0, 0) };
        Grid.SetColumn(right, 1);
        _main.Children.Add(right);
        Place(side, Label("Слои", 22), Dock.Top);
        Place(side, new ScrollViewer { Content = _layers, MaxHeight = 178, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new(0, 10, 0, 0) }, Dock.Top);
        Place(side, Rule(), Dock.Top);
        _replaceBackground = Button("Настроить общий фон", () => Select(null));
        _replaceBackground.Margin = new(0, 10, 0, 0);
        _replaceBackground.Height = 44;
        Place(side, _replaceBackground, Dock.Bottom);
        _scroll.Content = _props;
        side.Children.Add(_scroll);
        Loaded += (_, _) =>
        {
            controller.Changed += Changed;
            _window = Window.GetWindow(this);
            if (_window != null) _window.StateChanged += WindowStateChanged;
            Changed(null, EventArgs.Empty);
            UpdateVideoTimer();
        };
        Unloaded += (_, _) =>
        {
            controller.Changed -= Changed;
            if (_window != null) _window.StateChanged -= WindowStateChanged;
            _window = null;
            _timer.Stop();
        };
        _props.IsVisibleChanged += (_, _) => UpdateVideoTimer();
        InitializeEditor();
        _cards.Children.Add(Rule());
        var caption = Label("Встроенные темы", 16);
        caption.Margin = new(0, 0, 0, 6);
        _cards.Children.Add(caption);
        ShowDesign();
        UpdateThemeHeader();
    }

    private void Changed(object? sender, EventArgs e)
    {
        UpdateThemeHeader();
        var error = _controller.Error;
        if (_error.Text != (error ?? "")) _error.Text = error ?? "";
        var visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
        if (_error.Visibility != visibility) _error.Visibility = visibility;
        if (_position != null && !ReferenceEquals(_videoPlayer, _controller.Player(Design.Style)))
            UpdateVideoTimer();
    }

    private static void Place(DockPanel parent, UIElement child, Dock dock)
    {
        DockPanel.SetDock(child, dock);
        parent.Children.Add(child);
    }

    private static Border Rule() => new() { Height = 1, Background = Line, Margin = new(0, 13, 0, 12) };
    private static TextBlock Label(string text, double size = 17) => new() { Text = text,
        FontSize = size, FontWeight = size > 18 ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private static Button Button(object text, Action action, bool active = false, string? tip = null)
    {
        var b = new Button { Content = text, Padding = new(13, 5, 13, 5), Margin = new(0, 0, 6, 0), ToolTip = tip };
        if (active) { b.Background = Accent; b.Foreground = Paper; b.BorderBrush = Accent; b.FontWeight = FontWeights.SemiBold; }
        b.Click += (_, _) => action();
        return b;
    }

    private static StackPanel Row(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    private void ShowDesign()
    {
        _bar.Children.Clear();
        var top = new DockPanel { Margin = new(0, 0, 0, 10), Height = 40 };
        _bar.Children.Add(top);
        foreach (var (scene, title) in new[]
        {
            (StageScene.Intro, "Заставка"), (StageScene.Draw, "Розыгрыш"), (StageScene.Summary, "Итоги")
        })
        {
            var b = Button(title, () =>
            {
                if (_scene == scene) return;
                _scene = scene;
                _preview.Editing = scene;
                _selected = Design.Layers.LastOrDefault()?.Id;
                ShowDesign();
            }, scene == _scene);
            b.Width = 105;
            Place(top, b, Dock.Left);
        }
        AddCommands(top);
        if (_thumbnailScene != _scene)
        {
            if (_thumbnailScene != null) _cards.Children.RemoveAt(_cards.Children.Count - 1);
            _thumbnailScene = _scene;
            _themeCards.Clear();
            _cards.Children.Add(ThemeCards());
            UpdateThemeHeader();
        }
        ShowLayers();
    }

    private UniformGrid ThemeCards()
    {
        var cards = new UniformGrid { Rows = 1, Columns = 4 };
        foreach (var theme in Enum.GetValues<SceneTheme>())
        {
            var title = SceneDesign.Names[(int)theme];
            var thumbnail = new Viewbox { Height = 74, Child = new SceneControl(_controller,
                SceneDesign.BuiltIn(_scene, theme), _scene) { Width = 1920, Height = 1080 } };
            var panel = new StackPanel();
            panel.Children.Add(thumbnail);
            var label = Label(title, 15);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            label.Margin = new(0, 3, 0, 0);
            panel.Children.Add(label);
            var button = Button(panel, () =>
            {
                if (_controller.CurrentBuiltIn == theme && !_controller.ThemeEdited) return;
                SwitchTheme(() => _controller.OpenBuiltIn(theme));
            }, tip: $"Применить тему «{title}» ко всем экранам");
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new(0, 0, 6, 0);
            button.Padding = new(4);
            _themeCards.Add(theme, button);
            cards.Children.Add(button);
        }
        return cards;
    }

    partial void InitializeEditor();
    partial void AddCommands(DockPanel panel);
    partial void ShowLayers();
}
