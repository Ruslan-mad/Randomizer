using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static Randomizer.Stage.StageArt;

namespace Randomizer.Stage;

public sealed partial class AppearanceEditorControl
{
    private static readonly string[] Families = new[] { SceneDesign.GoldFont, SceneDesign.NeonFont }
        .Concat(Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(f => f)).ToArray();
    private Action<StageStyle, MediaPlayer?>? _position;
    private MediaPlayer? _videoPlayer;

    private void WindowStateChanged(object? sender, EventArgs e) => UpdateVideoTimer();

    private void UpdateVideoTimer()
    {
        if (!IsLoaded || !_props.IsVisible || _position == null || _window?.WindowState == WindowState.Minimized)
        {
            _timer.Stop();
            return;
        }
        UpdateVideoPosition();
        _timer.IsEnabled = _videoPlayer != null;
    }

    private void UpdateVideoPosition()
    {
        var style = Design.Style;
        _videoPlayer = _controller.Player(style);
        _position?.Invoke(style, _videoPlayer);
    }

    private void Properties()
    {
        _position = null;
        _videoPlayer = null;
        _timer.Stop();
        ClosePalette();
        _props.Children.Clear();
        var layer = Selected;
        if (layer == null)
        {
            _props.Children.Add(Label("Общий фон", 21));
            _props.Children.Add(new TextBlock { Text = "Для заставки, розыгрыша и итогов", FontSize = 14,
                Foreground = Ink("#ACB1B6"), Margin = new(0, 3, 0, 8), TextWrapping = TextWrapping.Wrap });
            if (!Design.Style.Locked) BackgroundOptions();
            else _props.Children.Add(Label("Общий фон заблокирован"));
            return;
        }
        var heading = new DockPanel { Margin = new(0, 0, 0, 8) };
        Place(heading, Label(layer.Name, 21), Dock.Left);
        if (!layer.Locked)
        {
            var align = Row();
            for (int i = -1; i <= 1; i++)
            {
                var a = i;
                align.Children.Add(Glyph(new[] { "\uE8E4", "\uE8E3", "\uE8E2" }[i + 1],
                    new[] { "По левому краю", "По центру", "По правому краю" }[i + 1], () =>
                    {
                        Update(l => l with { Align = a, X = 960 + a * (960 - l.Width / 2) });
                        Properties();
                    }, i == layer.Align));
            }
            align.HorizontalAlignment = HorizontalAlignment.Right;
            heading.Children.Add(align);
        }
        _props.Children.Add(heading);
        if (layer.Locked)
        {
            _props.Children.Add(Label("Слой заблокирован"));
            return;
        }
        if (layer.Kind == "Logo")
        {
            _props.Children.Add(Button(layer.Text == "" ? "Заменить логотип" : Path.GetFileName(layer.Text),
                () => PickMedia("Replace"), tip: "Выбрать другой логотип"));
        }
        else TextOptions(layer);
        _props.Children.Add(Rule());
        _props.Children.Add(Label("Положение и размер", 19));
        Add("Центр", Pair(Number(layer.X, 0, 1920, v => Update(l => l with { X = v }), "X"),
            Number(layer.Y, 0, 1080, v => Update(l => l with { Y = v }), "Y")));
        Add("Ш × В", Pair(Number(layer.Width, 20, 1920, v => Resize(v, true), "Ширина"),
            Number(layer.Height, 20, 1080, v => Resize(v, false), "Высота")));
        Toggle("Сохранять пропорции", layer.Proportional, on => Update(l => l with { Proportional = on }));
        Range("Видимость", layer.Opacity * 100, layer.Kind == "Number" ? 30 : 0, 100,
            (v, key) => Update(l => l with { Opacity = v / 100 }, gesture: key), "%");
        var actions = Row(Glyph("\uE74A", "Поднять слой", () => Order(layer, 1)),
            Glyph("\uE74B", "Опустить слой", () => Order(layer, -1)));
        if (layer.Kind != "Number") actions.Children.Add(Button("Удалить", () => Remove(layer)));
        actions.Margin = new(0, 10, 0, 6);
        _props.Children.Add(actions);
    }

    private void Resize(double value, bool width)
    {
        Update(l =>
        {
            var k = value / (width ? l.Width : l.Height);
            if (l.Proportional) k = Math.Min(k, Math.Min(1920 / l.Width, 1080 / l.Height));
            return l with { Width = width || l.Proportional ? l.Width * k : l.Width,
                Height = !width || l.Proportional ? l.Height * k : l.Height, FontSize = l.Proportional ? l.FontSize * k : l.FontSize };
        });
    }

    private void TextOptions(StageLayer layer)
    {
        if (layer.Kind == "Text")
        {
            var text = new TextBox { Text = layer.Text, AcceptsReturn = true, MaxLength = 1000, MinHeight = 38,
                MaxHeight = 110, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            text.TextChanged += (_, _) => Update(l => l with { Text = text.Text }, gesture: text);
            _props.Children.Add(text);
        }
        var families = layer.Kind == "Text" ? Families.Skip(2).ToArray() : Families;
        Add("Шрифт", Combo(families, Array.IndexOf(families, layer.FontFamily), i =>
        {
            Update(l => l with { FontFamily = families[i] });
            Properties();
        }));
        Range("Размер", layer.FontSize, 8, 1600, (v, key) => Update(l =>
        {
            double k = v / l.FontSize;
            if (k <= 1) return l with { FontSize = v };
            double minHeight = v * .73;
            double height = Math.Max(l.Height, minHeight);
            return l with { FontSize = v, Height = height, Width = Math.Max(l.Width, height * l.Width / l.Height) };
        }, gesture: key));
        var colors = new[] { "Цвет", "Градиент", "Золото" };
        var swatch = new Border { Width = 45, CornerRadius = new(4), Margin = new(0, 3, 5, 3),
            Background = layer.Gold ? new LinearGradientBrush(Colors.LemonChiffon, Colors.Goldenrod, 65) :
                layer.EndColor == null ? Ink(layer.Color) : new LinearGradientBrush(Ink(layer.Color).Color, Ink(layer.EndColor).Color, 90) };
        var fill = new DockPanel();
        Place(fill, swatch, Dock.Left);
        fill.Children.Add(Combo(colors, layer.Gold ? 2 : layer.EndColor != null ? 1 : 0, i =>
        {
            Update(l => l with { Gold = i == 2, EndColor = i == 1 ? "#35D7E5" : null });
            Properties();
        }));
        Add("Заливка", fill);
        void SetFill(string color, object key, bool end)
        {
            Update(l => end ? l with { EndColor = color } : l with { Color = color }, gesture: key);
            if (Selected is { } updated)
                swatch.Background = updated.EndColor is { } fade
                    ? new LinearGradientBrush(Ink(updated.Color).Color, Ink(fade).Color, 90) : Ink(updated.Color);
        }
        if (!layer.Gold)
        {
            Add("Цвет", ColorBox(layer.Color, (c, key) => SetFill(c, key, false)));
            if (layer.EndColor != null) Add("Переход", ColorBox(layer.EndColor, (c, key) => SetFill(c, key, true)));
        }
        Toggle("Обводка", layer.Stroke > 0, on => Update(l => l with { Stroke = on ? 4 : 0 }), true);
        if (layer.Stroke > 0)
        {
            Range("Толщина", layer.Stroke, 1, 50, (v, key) => Update(l => l with { Stroke = v }, gesture: key));
            Add("Цвет", ColorBox(layer.StrokeColor, (c, key) => Update(l => l with { StrokeColor = c }, gesture: key)));
        }
        Toggle("Тень", layer.Shadow > 0, on => Update(l => l with { Shadow = on ? 12 : 0 }), true);
        if (layer.Shadow > 0)
        {
            Range("Смещение", layer.Shadow, 1, 80, (v, key) => Update(l => l with { Shadow = v }, gesture: key));
            Range("Размытие", layer.ShadowBlur, 0, 60, (v, key) => Update(l => l with { ShadowBlur = v }, gesture: key));
            Add("Цвет", ColorBox(layer.ShadowColor, (c, key) => Update(l => l with { ShadowColor = c }, gesture: key)));
        }
        Toggle("Свечение", layer.Glow > 0, on => Update(l => l with { Glow = on ? 14 : 0 }), true);
        if (layer.Glow > 0)
        {
            Range("Радиус", layer.Glow, 1, 70, (v, key) => Update(l => l with { Glow = v }, gesture: key));
            Add("Цвет", ColorBox(layer.GlowColor, (c, key) => Update(l => l with { GlowColor = c }, gesture: key)));
        }
        Range("Интервал", layer.Tracking, 0, 80, (v, key) => Update(l => l with { Tracking = v }, gesture: key));
        if (layer.Kind == "Text")
            Range("Строки", layer.LineHeight * 100, 75, 250, (v, key) => Update(l => l with { LineHeight = v / 100 }, gesture: key), "%");
        if (layer.FontFamily != SceneDesign.GoldFont && layer.FontFamily != SceneDesign.NeonFont)
        {
            Toggle("Полужирный", layer.Bold, on => Update(l => l with { Bold = on }));
            Toggle("Курсив", layer.Italic, on => Update(l => l with { Italic = on }));
        }
    }

    private void Add(string name, FrameworkElement control)
    {
        var row = new DockPanel { Margin = new(0, 5, 2, 5), MinHeight = 36 };
        var label = Label(name);
        label.Width = 105;
        Place(row, label, Dock.Left);
        row.Children.Add(control);
        _props.Children.Add(row);
    }

    private static UniformGrid Pair(UIElement a, UIElement b)
    {
        var pair = new UniformGrid { Rows = 1 };
        pair.Children.Add(a);
        pair.Children.Add(b);
        return pair;
    }

    private static ComboBox Combo(string[] values, int index, Action<int> action)
    {
        var combo = new ComboBox { ItemsSource = values, SelectedIndex = index, FontSize = 16, MaxDropDownHeight = 320 };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) action(combo.SelectedIndex); };
        return combo;
    }

    private static TextBox Number(double current, double min, double max, Action<double> set, string hint = "")
    {
        var input = new TextBox { Text = current.ToString("0.#"), Padding = new(6, 3, 6, 3),
            ToolTip = hint, Margin = new(3, 0, 0, 0), TextAlignment = TextAlignment.Center };
        void Commit()
        {
            if (double.TryParse(input.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v))
            {
                var next = Math.Clamp(v, min, max);
                set(next);
                current = next;
            }
            input.Text = current.ToString("0.#");
        }
        input.LostKeyboardFocus += (_, _) => Commit();
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        return input;
    }

    private void Toggle(string text, bool current, Action<bool> set, bool refresh = false)
    {
        var check = new CheckBox { Content = text, IsChecked = current, Margin = new(0, 8, 6, 8), MinHeight = 28 };
        check.Click += (_, _) => { set(check.IsChecked == true); if (refresh) Properties(); };
        _props.Children.Add(check);
    }

    private void Range(string name, double value, double min, double max, Action<double, object> set, string unit = "px")
    {
        var row = new DockPanel();
        var slider = new Slider { Minimum = min, Maximum = max, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new(0, 0, 5, 0) };
        var input = Number(value, min, max, v => slider.Value = v, unit);
        input.Width = 72;
        input.FontSize = 16;
        Place(row, input, Dock.Right);
        row.Children.Add(slider);
        object key = new();
        slider.PreviewMouseDown += (_, _) => key = new();
        slider.ValueChanged += (_, _) =>
        {
            input.Text = slider.Value.ToString("0");
            set(slider.Value, key);
        };
        Add(name, row);
    }

    private void BackgroundOptions()
    {
        var s = Design.Style;
        var tabs = new UniformGrid { Rows = 1, Margin = new(0, 10, 0, 7) };
        foreach (var kind in new[] { Backdrop.Solid, Backdrop.Gradient, Backdrop.Image, Backdrop.Video })
        {
            var b = Button(new[] { "", "Цвет", "Градиент", "Фото", "Видео" }[(int)kind], () =>
            {
                if (kind is Backdrop.Image or Backdrop.Video) PickMedia(kind.ToString());
                else { SetStyle(Design.Style with { Background = kind, File = null, OffsetX = 0, OffsetY = 0 }); Properties(); }
            }, kind == s.Background);
            b.FontSize = 15;
            b.Padding = new(1, 7, 1, 7);
            b.Margin = new(1, 0, 1, 0);
            tabs.Children.Add(b);
        }
        _props.Children.Add(tabs);
        if (s.Background is Backdrop.Solid or Backdrop.Gradient)
            Add("Цвет", ColorBox(s.Color, (c, key) => SetStyle(Design.Style with { Color = c }, key)));
        if (s.Background == Backdrop.Gradient)
            Add("Переход", ColorBox(s.EndColor, (c, key) => SetStyle(Design.Style with { EndColor = c }, key)));
        if (s.Background is Backdrop.Image or Backdrop.Video)
        {
            var b = Button(Label(Path.GetFileName(s.File) ?? "Выбрать файл"), () => PickMedia(s.Background.ToString()));
            b.Margin = new(0, 5, 0, 8);
            _props.Children.Add(b);
            Add("Масштаб", Combo(["Заполнить", "Вписать"], s.Cover ? 0 : 1, i => SetStyle(Design.Style with { Cover = i == 0 })));
            if (s.CanMoveBackdrop)
            {
                _props.Children.Add(new TextBlock
                {
                    Text = "Перетащите фон на свободном участке холста или используйте стрелки.",
                    FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 4)
                });
                _props.Children.Add(Button("По центру", () => SetStyle(Design.Style.WithBackdropOffset(0, 0))));
            }
        }
        Range("Затемнение", s.Dim * 100, 0, 100, (v, key) => SetStyle(Design.Style with { Dim = v / 100 }, key), "%");
        if (s.Background == Backdrop.Video)
        {
            Toggle("Зациклить", s.Loop, on => SetStyle(Design.Style with { Loop = on }));
            Toggle("Звук видео", s.Volume > 0, on => SetStyle(Design.Style with { Volume = on ? .5 : 0 }), true);
            if (s.Volume > 0) Range("Громкость", s.Volume * 100, 1, 100,
                (v, key) => SetStyle(Design.Style with { Volume = v / 100 }, key), "%");
            VideoControls();
        }
        if (s.Background != Backdrop.Theme)
        {
            _props.Children.Add(Rule());
            _props.Children.Add(Button("Вернуть фон темы", () =>
            {
                SetStyle(new StageStyle(s.Theme));
                ShowLayers();
            }));
        }
    }

    private void VideoControls()
    {
        var time = Label("", 14);
        var slider = new Slider { Minimum = 0, Maximum = 0 };
        var pause = Button("", () =>
        {
            var style = Design.Style;
            _controller.Pause(style, !_controller.Paused(style));
            UpdateVideoPosition();
        });
        pause.Width = 88;
        pause.Padding = new(4);
        var toolbar = new DockPanel { Margin = new(0, 6, 4, 8) };
        Place(toolbar, pause, Dock.Left);
        toolbar.Children.Add(slider);
        var controls = new StackPanel { Visibility = Visibility.Collapsed };
        controls.Children.Add(toolbar);
        controls.Children.Add(time);
        _props.Children.Add(controls);
        bool changing = false;
        slider.ValueChanged += (_, _) =>
        {
            if (!changing && _videoPlayer != null)
                _controller.Seek(Design.Style, TimeSpan.FromSeconds(slider.Value));
        };
        _position = (style, player) =>
        {
            controls.Visibility = player == null ? Visibility.Collapsed : Visibility.Visible;
            if (player == null) return;
            changing = true;
            var duration = player.NaturalDuration;
            var maximum = duration.HasTimeSpan ? duration.TimeSpan.TotalSeconds : 0;
            if (slider.Maximum != maximum) slider.Maximum = maximum;
            var position = _controller.EditorPosition(style, player);
            var value = Math.Clamp(position.TotalSeconds, 0, maximum);
            if (!slider.IsMouseCaptureWithin && slider.Value != value) slider.Value = value;
            var text = $"{position:hh\\:mm\\:ss}   /   {TimeSpan.FromSeconds(maximum):hh\\:mm\\:ss}";
            if (time.Text != text) time.Text = text;
            var caption = _controller.Paused(style) ? "Пуск" : "Пауза";
            if (!Equals(pause.Content, caption)) pause.Content = caption;
            changing = false;
        };
        UpdateVideoTimer();
    }

    public bool ImportingMedia { get; private set; }

    private async void PickMedia(string kind)
    {
        if (ImportingMedia) return;
        bool video = kind == "Video";
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = video ? "Видео|*.mp4;*.wmv;*.avi;*.mov;*.m4v|Все файлы|*.*" :
                "Изображения|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff|Все файлы|*.*"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var scene = _scene;
        var before = Design;
        var id = _selected;
        ImportingMedia = true;
        try
        {
            _controller.Report(null);
            var file = await _controller.ImportAsync(dialog.FileName);
            if (!CanApply()) return;
            if (video)
            {
                if (!await _controller.PrepareVideo(scene, file)) return;
                if (!CanApply()) return;
                SetStyle(_controller.SharedStyle with { Background = Backdrop.Video, File = file, Volume = 0, OffsetX = 0, OffsetY = 0 });
            }
            else
            {
                var image = _controller.Image(file);
                if (kind == "Logo")
                {
                    var r = Fit(image.PixelWidth, image.PixelHeight, new(0, 0, 470, 240));
                    var logo = new StageLayer(Guid.NewGuid(), "Логотип", kind, file, 960, 540, r.Width, r.Height);
                    _controller.SetLayer(scene, logo);
                    _selected = logo.Id;
                }
                else if (kind == "Replace") Update(l => l with { Text = file }, id);
                else SetStyle(Design.Style with { Background = Backdrop.Image, File = file, OffsetX = 0, OffsetY = 0 });
            }
            ShowLayers();
        }
        catch (Exception ex) { _controller.Report($"Не удалось добавить файл. {ex.Message}"); }
        finally { ImportingMedia = false; }

        bool CanApply()
        {
            if (!_main.IsVisible) return false;
            if (_scene == scene && before == Design) return true;
            _controller.Report("Оформление изменилось. Выберите файл ещё раз.");
            return false;
        }
    }
}
