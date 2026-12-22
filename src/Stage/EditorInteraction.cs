using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static Randomizer.Stage.StageArt;

namespace Randomizer.Stage;

public sealed partial class AppearanceEditorControl
{
    private readonly Canvas _outline = new() { IsHitTestVisible = false };
    private Point _origin;
    private StageLayer? _drag;
    private StageStyle? _backdropDrag;
    private (int X, int Y) _handle;
    private object _gesture = new();
    private bool _snap = true;
    private readonly Button _replaceBackground;

    partial void InitializeEditor()
    {
        _stage.Children.Add(_outline);
        _stage.MouseLeftButtonDown += StartDrag;
        _stage.MouseMove += MoveDrag;
        _stage.LostMouseCapture += (_, _) => EndDrag();
        _stage.MouseLeftButtonUp += (_, _) => _stage.ReleaseMouseCapture();
        PreviewKeyDown += Keys;
        _timer.Tick += (_, _) => UpdateVideoPosition();
    }

    partial void AddCommands(DockPanel panel)
    {
        var add = Row(Button("＋  Текст", () =>
        {
            var layer = new StageLayer(Guid.NewGuid(), "Текст", "Text", "Новый текст", 960, 820, 850, 130,
                Color: SceneDesign.Inks[(int)Design.Style.Theme]);
            _controller.SetLayer(_scene, layer);
            Select(layer.Id);
        }), Button("＋  Логотип", () => PickMedia("Logo")));
        add.Margin = new(18, 0, 0, 0);
        Place(panel, add, Dock.Left);
        var actions = Row(Glyph("\uE7A7", "Отменить • Ctrl+Z", () => Undo(false)),
            Glyph("\uE7A6", "Повторить • Ctrl+Y", () => Undo(true)),
            Glyph("\uE80A", "Привязка к направляющим", () => { _snap = !_snap; ShowDesign(); }, _snap),
            Glyph("\uE740", "Развернуть или свернуть холст", () =>
                _cards.Visibility = _cards.IsVisible ? Visibility.Collapsed : Visibility.Visible));
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        panel.Children.Add(actions);
    }

    private static Button Glyph(string icon, string tip, Action click, bool active = false, bool bare = false)
    {
        var b = Button(new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = bare ? 17 : 20, VerticalAlignment = VerticalAlignment.Center }, click, false, tip);
        b.Width = bare ? 31 : 48;
        b.Padding = new(2);
        b.Margin = new(1, 0, 2, 0);
        if (bare) b.BorderThickness = new(0);
        if (active) { b.Foreground = Accent; b.BorderBrush = Accent; b.Background = Ink("#173B31"); }
        return b;
    }

    private void Select(Guid? id)
    {
        _selected = id;
        _scroll.ScrollToTop();
        ShowLayers();
        Focus();
    }

    private void Undo(bool redo)
    {
        if (!_controller.Undo(_scene, redo)) return;
        if (_selected != null && Selected == null) _selected = Design.Layers.LastOrDefault()?.Id;
        ShowLayers();
        Focus();
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (_body.Content != _main || _prompt.Content != null) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y)
        {
            Undo(e.Key == Key.Y);
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is TextBox or ComboBox or Slider) return;
        var layer = Selected;
        if (e.Key == Key.Delete && layer is { Locked: false })
        {
            Remove(layer);
            e.Handled = true;
            return;
        }
        var dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
        var dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
        if (dx == 0 && dy == 0) return;
        var step = _controller.NudgeStep;
        if (layer is { Locked: false })
            _controller.SetLayer(_scene, layer with { X = layer.X + dx * step, Y = layer.Y + dy * step });
        else if (_selected == null && Design.Style.CanMoveBackdrop)
            SetStyle(Design.Style.WithBackdropOffset(Design.Style.OffsetX + dx * step, Design.Style.OffsetY + dy * step));
        else return;
        ShowLayers();
        e.Handled = true;
    }

    private void Remove(StageLayer layer)
    {
        if (layer.Kind == "Number" || layer.Locked) return;
        _controller.Apply(_scene, Design with { Layers = Design.Layers.Where(x => x.Id != layer.Id).ToArray() });
        Select(Design.Layers.LastOrDefault()?.Id);
    }

    private void Order(StageLayer layer, int delta)
    {
        var layers = Design.Layers.ToArray();
        int i = Array.FindIndex(layers, x => x.Id == layer.Id), j = i + delta;
        if (j < 0 || j >= layers.Length) return;
        (layers[i], layers[j]) = (layers[j], layers[i]);
        _controller.Apply(_scene, Design with { Layers = layers });
        ShowLayers();
    }

    partial void ShowLayers()
    {
        _layers.Children.Clear();
        foreach (var l in Design.Layers.Reverse()) LayerRow(l);
        LayerRow(null);
        _replaceBackground.Visibility = Selected == null ? Visibility.Collapsed : Visibility.Visible;
        Outline();
        Properties();
    }

    private void LayerRow(StageLayer? layer)
    {
        var isSelected = _selected == layer?.Id;
        var locked = layer?.Locked ?? Design.Style.Locked;
        var visible = layer?.Visible ?? Design.Style.Visible;
        var icon = layer?.Kind switch { "Number" => "#", "Text" => "Т", _ => "▧" };
        var row = new DockPanel { Height = 41, Margin = new(4, 0, 3, 0) };
        if (layer?.Kind != "Number")
            Place(row, Glyph(visible ? "\uE7B3" : "\uED1A",
                (visible ? "Скрыть " : "Показать ") + (layer == null ? "общий фон" : "слой"), () =>
            {
                if (layer == null) SetStyle(Design.Style with { Visible = !visible });
                else Update(l => l with { Visible = !l.Visible }, layer.Id);
                ShowLayers();
            }, bare: true), Dock.Right);
        else Place(row, new Border { Width = 34, ToolTip = "Номер всегда виден во время розыгрыша" }, Dock.Right);
        Place(row, Glyph(locked ? "\uE72E" : "\uE785",
            (locked ? "Разблокировать " : "Заблокировать ") + (layer == null ? "общий фон" : "слой"), () =>
        {
            if (layer == null) SetStyle(Design.Style with { Locked = !locked });
            else Update(l => l with { Locked = !l.Locked }, layer.Id);
            ShowLayers();
        }, locked, true), Dock.Right);
        var select = Button(icon + "     " + (layer?.Name ?? "Общий фон"), () => Select(layer?.Id));
        select.HorizontalContentAlignment = HorizontalAlignment.Left;
        select.BorderThickness = new(0);
        select.Padding = new(9, 2, 3, 2);
        if (isSelected) select.Foreground = Accent;
        if (!visible) select.Opacity = .55;
        row.Children.Add(select);
        _layers.Children.Add(new Border { Child = row, CornerRadius = new(5), BorderThickness = isSelected ? new(1) : new(0, 0, 0, 1),
            BorderBrush = isSelected ? Ink("#269B75") : Line, Background = isSelected ? Ink("#193D33") : Brushes.Transparent });
    }

    private void Update(Func<StageLayer, StageLayer> edit, Guid? id = null, object? gesture = null)
    {
        var layer = Design.Layers.FirstOrDefault(l => l.Id == (id ?? _selected));
        if (layer == null) return;
        _controller.SetLayer(_scene, edit(layer), gesture);
        Outline();
    }

    private void SetStyle(StageStyle style, object? gesture = null) =>
        _controller.SetStyle(_scene, style, gesture);

    private static IEnumerable<(int X, int Y, Point Point)> Handles(StageLayer l)
    {
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
                if (x != 0 || y != 0) yield return (x, y, new(l.X + x * l.Width / 2, l.Y + y * l.Height / 2));
    }

    private void Outline()
    {
        _outline.Children.Clear();
        if (_selected == null && Design.Style.CanMoveBackdrop)
        {
            var backdrop = new Rectangle { Width = 1914, Height = 1074, Stroke = Accent,
                StrokeThickness = 4, StrokeDashArray = [8, 6] };
            Canvas.SetLeft(backdrop, 3);
            Canvas.SetTop(backdrop, 3);
            _outline.Children.Add(backdrop);
            return;
        }
        if (Selected is not { Visible: true } layer) return;
        void RectAt(Rect rect, bool handle)
        {
            var r = new Rectangle { Width = rect.Width, Height = rect.Height, StrokeThickness = handle ? 2 : 4,
                Stroke = layer.Locked ? Brushes.Silver : Accent, Fill = handle ? Brushes.White : null };
            Canvas.SetLeft(r, rect.Left);
            Canvas.SetTop(r, rect.Top);
            _outline.Children.Add(r);
        }
        RectAt(layer.Bounds, false);
        if (layer.Locked) return;
        foreach (var handle in Handles(layer)) RectAt(new(handle.Point.X - 14, handle.Point.Y - 14, 28, 28), true);
        if (_drag == null || !_snap) return;
        foreach (var x in new[] { 96, 960, 1824 })
            _outline.Children.Add(new Line { X1 = x, X2 = x, Y2 = 1080, Stroke = Accent, StrokeThickness = 2,
                StrokeDashArray = [10, 7], Opacity = .8 });
        foreach (var y in new[] { 54, 540, 1026 })
            _outline.Children.Add(new Line { X2 = 1920, Y1 = y, Y2 = y, Stroke = Accent, StrokeThickness = 2,
                StrokeDashArray = [10, 7], Opacity = .8 });
    }

    private StageLayer? LayerAt(Point p) => Design.Layers.LastOrDefault(x => x.Visible && x.Bounds.Contains(p));

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (!BeginDrag(e.GetPosition(_stage))) return;
        _stage.CaptureMouse();
        e.Handled = true;
    }

    private bool BeginDrag(Point p)
    {
        var l = Selected;
        _drag = null;
        _backdropDrag = null;
        _handle = (0, 0);
        if (l is { Locked: false, Visible: true })
        {
            var h = Handles(l).FirstOrDefault(h => (h.Point - p).Length < 26);
            _handle = (h.X, h.Y);
        }
        if (_handle == (0, 0)) l = LayerAt(p);
        Select(l?.Id);
        if (l is { Locked: true }) return false;
        if (l == null)
        {
            if (!Design.Style.CanMoveBackdrop) return false;
            _backdropDrag = Design.Style;
            _stage.Cursor = Cursors.SizeAll;
        }
        else _drag = l;
        _origin = p;
        _gesture = new();
        return true;
    }

    private void MoveDrag(object sender, MouseEventArgs e) => MoveDragTo(e.GetPosition(_stage));

    private void MoveDragTo(Point p)
    {
        if (_backdropDrag is { } original)
        {
            var style = Design.Style;
            if (style.CanMoveBackdrop && style.Background == original.Background && style.File == original.File)
            {
                var displacement = p - _origin;
                SetStyle(style.WithBackdropOffset(original.OffsetX + displacement.X, original.OffsetY + displacement.Y), _gesture);
            }
            return;
        }
        if (_drag is not { } l)
        {
            var h = Selected is { Locked: false, Visible: true } selected ?
                Handles(selected).FirstOrDefault(h => (h.Point - p).Length < 26) : default;
            var target = LayerAt(p);
            _stage.Cursor = (h.X, h.Y) switch
            {
                (0, 0) => target is { Locked: false } ||
                    target == null && _selected == null && Design.Style.CanMoveBackdrop ? Cursors.SizeAll : Cursors.Arrow,
                (0, _) => Cursors.SizeNS, (_, 0) => Cursors.SizeWE,
                _ => h.X == h.Y ? Cursors.SizeNWSE : Cursors.SizeNESW
            };
            return;
        }
        static double Snap(double center, double length, double total)
        {
            foreach (var guide in new[] { total / 2, total * .05 + length / 2, total * .95 - length / 2 })
                if (Math.Abs(center - guide) < 13) return guide;
            return center;
        }
        var d = p - _origin;
        if (_handle == (0, 0))
        {
            var x = l.X + d.X;
            var y = l.Y + d.Y;
            if (_snap && Keyboard.Modifiers != ModifierKeys.Alt)
            {
                x = Snap(x, l.Width, 1920);
                y = Snap(y, l.Height, 1080);
            }
            _controller.SetLayer(_scene, l with { X = x, Y = y }, _gesture);
        }
        else
        {
            var (sx, sy) = _handle;
            var w = Math.Clamp(l.Width + sx * d.X, 20, 1920);
            var h = Math.Clamp(l.Height + sy * d.Y, 20, 1080);
            if (l.Proportional || Keyboard.Modifiers == ModifierKeys.Shift)
            {
                var k = Math.Abs(w / l.Width - 1) > Math.Abs(h / l.Height - 1) ? w / l.Width : h / l.Height;
                k = Math.Min(k, Math.Min(1920 / l.Width, 1080 / l.Height));
                w = l.Width * k;
                h = l.Height * k;
            }
            _controller.SetLayer(_scene, l with { Width = w, Height = h,
                X = l.X + sx * (w - l.Width) / 2, Y = l.Y + sy * (h - l.Height) / 2,
                FontSize = l.FontSize * h / l.Height }, _gesture);
        }
        Outline();
    }

    private void EndDrag()
    {
        _drag = null;
        _backdropDrag = null;
        ShowLayers();
    }
}
