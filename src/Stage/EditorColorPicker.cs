using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static Randomizer.Stage.StageArt;

namespace Randomizer.Stage;

public sealed partial class AppearanceEditorControl
{
    private Border? _palette;
    private Button? _paletteOwner;

    private void ClosePalette()
    {
        if (_palette == null) return;
        PreviewKeyDown -= PaletteKeyDown;
        _props.Children.Remove(_palette);
        _palette = null;
        _paletteOwner = null;
    }

    private void PaletteKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        _paletteOwner?.Focus();
        ClosePalette();
        e.Handled = true;
    }

    private Button ColorBox(string color, Action<string, object> set)
    {
        var chip = new Border { Background = Ink(color), CornerRadius = new(3), Height = 20,
            BorderBrush = Ink("#777D80"), BorderThickness = new(1) };
        var content = new DockPanel();
        Place(content, new TextBlock { Text = "▾", Margin = new(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }, Dock.Right);
        content.Children.Add(chip);
        var owner = new Button { Content = content, ToolTip = "Выбрать цвет", HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new(7, 4, 7, 4) };
        owner.Click += (_, _) =>
        {
            bool open = _paletteOwner == owner;
            ClosePalette();
            if (open || owner.Parent is not DockPanel row) return;
            _paletteOwner = owner;
            _palette = BuildPalette(color, (hex, gesture) =>
            {
                if (string.Equals(color, hex, StringComparison.OrdinalIgnoreCase)) return;
                color = hex;
                chip.Background = Ink(hex);
                set(hex, gesture);
            });
            _props.Children.Insert(_props.Children.IndexOf(row) + 1, _palette);
            PreviewKeyDown += PaletteKeyDown;
            _palette.UpdateLayout();
            _palette.BringIntoView();
        };
        return owner;
    }

    private Border BuildPalette(string initial, Action<string, object> apply)
    {
        var stack = new StackPanel();
        var panel = new Border { Background = Ink("#22272B"), BorderBrush = Line, BorderThickness = new(1),
            CornerRadius = new(6), Padding = new(10), Margin = new(0, 0, 3, 5), Child = stack };
        var presets = new UniformGrid { Rows = 1, Margin = new(0, 0, 0, 9) };
        stack.Children.Add(presets);
        var fields = new DockPanel { Height = 126 };
        var hueField = new Grid { Width = 25, Margin = new(9, 0, 0, 0), Cursor = Cursors.Cross, ClipToBounds = true,
            ToolTip = "Оттенок" };
        var rainbow = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
        for (int i = 0; i <= 6; i++) rainbow.GradientStops.Add(new(HsvColor(i * 60, 1, 1), i / 6d));
        hueField.Background = rainbow;
        Place(fields, hueField, Dock.Right);
        var field = new Grid { Cursor = Cursors.Cross, ClipToBounds = true, ToolTip = "Насыщенность и яркость" };
        fields.Children.Add(field);
        stack.Children.Add(fields);
        field.Children.Add(new Border { Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
        field.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        var locator = new Canvas { IsHitTestVisible = false };
        var ring = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.Black, StrokeThickness = 4 };
        var inner = new Ellipse { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2 };
        locator.Children.Add(ring);
        locator.Children.Add(inner);
        field.Children.Add(locator);
        var hueLocator = new Canvas { IsHitTestVisible = false };
        var bar = new Border { Width = 25, Height = 5, Background = Brushes.White, BorderBrush = Brushes.Black, BorderThickness = new(1) };
        hueLocator.Children.Add(bar);
        hueField.Children.Add(hueLocator);
        var footer = new DockPanel { Margin = new(0, 9, 0, 0) };
        Place(footer, new TextBlock { Text = "HEX", Foreground = Ink("#BEC8CE"), VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13, Margin = new(0, 0, 7, 0) }, Dock.Left);
        var done = Button("Готово", () => { _paletteOwner?.Focus(); ClosePalette(); });
        done.Margin = new(8, 0, 0, 0);
        Place(footer, done, Dock.Right);
        var input = new TextBox { MaxLength = 7, FontSize = 15, Padding = new(6, 3, 6, 3), ToolTip = "Цвет в формате #RRGGBB" };
        footer.Children.Add(input);
        stack.Children.Add(footer);

        double h = 0, s = 0, v = 0;
        string current = initial;
        bool updating = false;
        void Mark()
        {
            double x = s * field.ActualWidth, y = (1 - v) * field.ActualHeight;
            Canvas.SetLeft(ring, x - 7);
            Canvas.SetTop(ring, y - 7);
            Canvas.SetLeft(inner, x - 6);
            Canvas.SetTop(inner, y - 6);
            Canvas.SetTop(bar, Math.Clamp(h / 360 * hueField.ActualHeight - 2.5, 0, Math.Max(0, hueField.ActualHeight - 5)));
        }
        void Refresh(bool updateInput)
        {
            field.Background = new SolidColorBrush(HsvColor(h, 1, 1));
            if (updateInput)
            {
                updating = true;
                input.Text = current;
                updating = false;
            }
            Mark();
        }
        void SelectColor(string hex, object key, bool updateInput)
        {
            var c = Ink(hex).Color;
            double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
            double d = max - min;
            if (d > 0) h = (360 + 60 * (max == c.R ? (c.G - c.B) / d : max == c.G ? (c.B - c.R) / d + 2 : (c.R - c.G) / d + 4)) % 360;
            s = max == 0 ? 0 : d / max;
            v = max / 255;
            current = hex;
            Refresh(updateInput);
            apply(hex, key);
        }
        foreach (var (hex, title) in new[] { ("#FFFFFF", "Белый"), ("#000000", "Чёрный"), ("#FFBF39", "Золотой"),
            ("#FF643F", "Коралловый"), ("#ED5199", "Малиновый"), ("#A07EFF", "Сиреневый"),
            ("#538DFF", "Синий"), ("#31CFE7", "Бирюзовый"), ("#54E2A3", "Мятный") })
        {
            var swatch = new Button { Background = Ink(hex), Height = 25, Margin = new(1), Padding = new(0),
                BorderBrush = Ink("#757E84"), ToolTip = title };
            swatch.Click += (_, _) => SelectColor(hex, new object(), true);
            presets.Children.Add(swatch);
        }
        void Track(Grid target, bool hue)
        {
            object gesture = new();
            void Move(Point p)
            {
                double y = Math.Clamp(p.Y / Math.Max(1, target.ActualHeight - 1), 0, 1);
                if (hue) h = y * 360;
                else { s = Math.Clamp(p.X / Math.Max(1, target.ActualWidth - 1), 0, 1); v = 1 - y; }
                var c = HsvColor(h, s, v);
                current = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                Refresh(true);
                apply(current, gesture);
            }
            target.MouseLeftButtonDown += (_, e) =>
            {
                gesture = new();
                target.CaptureMouse();
                Move(e.GetPosition(target));
                e.Handled = true;
            };
            target.MouseMove += (_, e) => { if (target.IsMouseCaptured) Move(e.GetPosition(target)); };
            target.MouseLeftButtonUp += (_, e) => { if (target.IsMouseCaptured) { target.ReleaseMouseCapture(); e.Handled = true; } };
        }
        Track(field, false);
        Track(hueField, true);
        object inputGesture = new();
        input.GotKeyboardFocus += (_, _) => inputGesture = new();
        input.TextChanged += (_, _) =>
        {
            string hex = input.Text.TrimStart('#');
            if (!updating && hex.Length == 6 && hex.All(Uri.IsHexDigit))
                SelectColor("#" + hex.ToUpperInvariant(), inputGesture, false);
        };
        input.LostKeyboardFocus += (_, _) => Refresh(true);
        field.SizeChanged += (_, _) => Mark();
        SelectColor(initial, new object(), true);
        return panel;
    }

    private static Color HsvColor(double hue, double saturation, double value)
    {
        double sector = hue % 360 / 60, chroma = value * saturation;
        double x = chroma * (1 - Math.Abs(sector % 2 - 1));
        (double r, double g, double b) = (int)sector switch
        {
            0 => (chroma, x, 0d), 1 => (x, chroma, 0d), 2 => (0d, chroma, x),
            3 => (0d, x, chroma), 4 => (x, 0d, chroma), _ => (chroma, 0d, x)
        };
        byte Channel(double n) => (byte)Math.Round(Math.Clamp(n + value - chroma, 0, 1) * 255);
        return Color.FromRgb(Channel(r), Channel(g), Channel(b));
    }
}
