using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.IO;
using System.Globalization;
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
    private readonly StackPanel _layers = new(), _props = new(), _bar = new(), _cards = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Grid _stage = new() { Width = 1920, Height = 1080, Background = Brushes.Black };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private Window? _window;
    private (StageScene Scene, SceneTheme Theme)? _cardSelection;

    public AppearanceEditorControl(AppearanceController controller)
    {
        _controller = controller;
        _preview = new SceneControl(controller) { Editing = _scene };
        _stage.Children.Add(_preview);
        _selected = Design.Layers.LastOrDefault()?.Id;
        FontSize = 17;
        Background = Paper;
        Foreground = Ink("#F1F2F4");
        Focusable = true;
        Content = _main;
        _main.ColumnDefinitions.Add(new());
        _main.ColumnDefinitions.Add(new() { Width = new GridLength(370) });
        var left = new DockPanel { Margin = new(18, 12, 16, 13) };
        _main.Children.Add(left);
        Place(left, _bar, Dock.Top);
        Place(left, _error, Dock.Top);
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
        _replaceBackground = Button("▧    Заменить фон", () => Select(null));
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
        ShowDesign();
    }

    private void Changed(object? sender, EventArgs e)
    {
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
        var top = new DockPanel { Margin = new(0, 0, 0, 12), Height = 41 };
        _bar.Children.Add(top);
        foreach (var scene in Enum.GetValues<StageScene>())
        {
            var b = Button(scene == StageScene.Draw ? "Розыгрыш" : "Заставка", () =>
            {
                var previous = _scene;
                _scene = scene;
                _preview.Editing = scene;
                _selected = Design.Layers.LastOrDefault()?.Id;
                if (previous != scene) ShowDesign();
                else ShowLayers();
            }, scene == _scene);
            b.Width = 136;
            Place(top, b, Dock.Left);
        }
        AddCommands(top);
        var cardSelection = (_scene, Design.Style.Theme);
        if (_cardSelection != cardSelection)
        {
            _cardSelection = cardSelection;
            _cards.Children.Clear();
            _cards.Children.Add(Rule());
            var bottom = new DockPanel { Margin = new(0, 0, 0, 10) };
            Place(bottom, Label("Темы", 22), Dock.Left);
            AddTemplateCommands(bottom);
            _cards.Children.Add(bottom);
            _cards.Children.Add(ThemeCards());
        }
        ShowLayers();
    }

    private UniformGrid ThemeCards()
    {
        var cards = new UniformGrid { Rows = 1, Columns = 4 };
        foreach (var theme in Enum.GetValues<SceneTheme>())
        {
            var d = SceneDesign.BuiltIn(_scene, theme);
            cards.Children.Add(Card(d, SceneDesign.Names[(int)theme], () =>
            {
                _controller.Apply(_scene, d);
                _selected = d.Layers.LastOrDefault()?.Id;
                Content = _main;
                ShowDesign();
            }, theme == Design.Style.Theme));
        }
        return cards;
    }

    private FrameworkElement Card(SceneDesign design, string title, Action action, bool selected = false)
    {
        var panel = new StackPanel { Margin = new(4, 0, 5, 0) };
        var frame = new Grid();
        frame.Children.Add(new Viewbox { Child = new SceneControl(_controller, design) { Width = 1920, Height = 1080 } });
        if (selected) frame.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Width = 24, Height = 24, CornerRadius = new(12), Background = Accent, Margin = new(7),
            Child = new TextBlock { Text = "✓", Foreground = Paper, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center } });
        var b = Button(frame, action);
        b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Stretch;
        b.Margin = new(0);
        b.Padding = new(2);
        b.BorderBrush = selected ? Accent : Line;
        b.BorderThickness = new(selected ? 2 : 1);
        panel.Children.Add(b);
        var label = Label(title);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new(0, 4, 0, 0);
        panel.Children.Add(label);
        return panel;
    }

    partial void InitializeEditor();
    partial void AddCommands(DockPanel panel);
    partial void AddTemplateCommands(DockPanel panel);
    partial void ShowLayers();
}
