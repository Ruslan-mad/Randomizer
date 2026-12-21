using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Randomizer;

public sealed partial class SoundController
{
    public FrameworkElement CreateSettings(Window owner)
    {
        var panel = new StackPanel { Name = "SoundPanel" };
        TextBlock.SetFontSize(panel, 18);
        panel.IsVisibleChanged += (_, _) => { if (!panel.IsVisible) StopPreview(); else Build(); };
        panel.Unloaded += (_, _) => StopPreview();

        void Build()
        {
            panel.Children.Clear();
            var header = new DockPanel { Height = 42 };
            var enabled = new CheckBox { Content = "Звук включён", IsChecked = Enabled, Name = "MasterEnabled" };
            DockPanel.SetDock(enabled, Dock.Right);
            header.Children.Add(enabled);
            header.Children.Add(new TextBlock { Text = "Звук", FontSize = 26, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(header);

            var master = Row(83, 39, 210, 0, 76);
            Add(master, Icon("\uE767"), 0);
            Add(master, new TextBlock { Text = "Общая громкость" }, 1);
            VolumeControl(master, 2, Volume, v => Volume = v);
            panel.Children.Add(master);
            var events = new StackPanel();
            panel.Children.Add(events);
            foreach (var cue in Cues)
            {
                events.Children.Add(Divider());
                events.Children.Add(EventRow(owner, cue));
            }
            panel.Children.Add(Divider());
            var footer = new DockPanel { Margin = new Thickness(0, 24, 0, 0), Height = 56 };
            var reset = new Button { Content = "Сбросить", Width = 208, Margin = new Thickness(0, 0, 18, 0) };
            reset.Click += (_, _) =>
            {
                if (MessageBox.Show(owner, "Вернуть встроенные звуки и исходную громкость? Ваши файлы останутся в папке Data.",
                    "Сбросить настройки звука", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Silence();
                settings = Defaults();
                Update();
                Build();
            };
            footer.Children.Add(reset);
            var sequence = new Button { Content = "▶    Прослушать розыгрыш", FontSize = 20, Name = "ListenAll" };
            sequence.SetResourceReference(FrameworkElement.StyleProperty, "Action");
            sequence.Click += async (_, _) =>
            {
                if (sequencePreview != null) { StopPreview(); return; }
                sequence.Content = "■    Остановить прослушивание";
                await PreviewSequence();
                sequence.Content = "▶    Прослушать розыгрыш";
            };
            footer.Children.Add(sequence);
            panel.Children.Add(footer);

            void RefreshEnabled()
            {
                master.IsEnabled = events.IsEnabled = sequence.IsEnabled = Enabled;
                events.Opacity = Enabled ? 1 : .55;
            }
            enabled.Click += (_, _) => { Enabled = enabled.IsChecked == true; RefreshEnabled(); };
            RefreshEnabled();
        }
        Build();
        return panel;
    }

    private FrameworkElement EventRow(Window owner, Cue cue)
    {
        var setting = settings.Events[cue.Key];
        var row = Row(89, 39, 178, 0, 65, 68, 0, 68, 66);
        Add(row, cue.Key == "Win"
            ? Outline("M6 2 H18 V8 A6 6 0 0 1 6 8 Z M6 4 H2 V7 Q2 11 7 11 M18 4 H22 V7 Q22 11 17 11 M12 14 V18 M7 21 H17 L15 18 H9 Z")
            : Icon(cue.Glyph), 0);
        Add(row, new TextBlock { Text = cue.Label }, 1);
        var select = new ComboBox { Height = 39, VerticalAlignment = VerticalAlignment.Center, FontSize = 17 };
        Add(row, select, 2);
        var browse = new Button
        {
            Content = Outline("M2 5 Q2 3 4 3 H9 L12 6 H20 Q22 6 22 8 V18 Q22 20 20 20 H4 Q2 20 2 18 Z"),
            Width = 48,
            Height = 39,
            Padding = new Thickness(0),
            ToolTip = "Выбрать аудиофайл"
        };
        Add(row, browse, 3);
        var play = new Button
        {
            Content = new Border
            {
                BorderBrush = Brushes.WhiteSmoke,
                BorderThickness = new Thickness(1.5),
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(19),
                Child = new TextBlock
                {
                    Text = "▶",
                    Margin = new Thickness(2, 0, 0, 0),
                    FontSize = 17,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            },
            Width = 42,
            Height = 42,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            ToolTip = "Прослушать"
        };
        Add(row, play, 4);
        VolumeControl(row, 5, setting.Volume, v => { setting.Volume = v; Update(); });
        var enabled = new CheckBox { IsChecked = setting.Enabled, ToolTip = $"Включить звук «{cue.Label}»", HorizontalAlignment = HorizontalAlignment.Right };
        Add(row, enabled, 7);

        bool filling = false;
        void Fill()
        {
            filling = true;
            select.Items.Clear();
            select.Items.Add(cue.Preset);
            bool custom = setting.File != cue.Path;
            if (custom)
                select.Items.Add(new TextBlock { Text = Path.GetFileName(setting.File), TextTrimming = TextTrimming.CharacterEllipsis });
            select.Items.Add("Выбрать файл…");
            select.SelectedIndex = custom ? 1 : 0;
            select.ToolTip = custom ? Path.GetFileName(setting.File) : cue.Preset;
            filling = false;
        }

        void Change(string relative)
        {
            CloseWhere(t => t.Cue == cue);
            setting.File = relative;
            Update();
            Fill();
        }

        void Browse()
        {
            var dialog = new OpenFileDialog { Filter = "Аудио (*.wav, *.mp3)|*.wav;*.mp3", Title = "Выберите звук" };
            if (dialog.ShowDialog(owner) != true) { Fill(); return; }
            try
            {
                string folder = Path.Combine(dataDirectory, "Audio");
                Directory.CreateDirectory(folder);
                string dest = Path.Combine(folder, Path.GetFileName(dialog.FileName));
                if (!string.Equals(dest, dialog.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 2; File.Exists(dest); i++)
                        dest = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(dialog.FileName)} ({i}){Path.GetExtension(dialog.FileName)}");
                    File.Copy(dialog.FileName, dest);
                }
                Change(Path.GetRelativePath(dataDirectory, dest));
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                report($"Не удалось скопировать звук. {ex.Message}");
                Fill();
            }
        }

        Fill();
        select.SelectionChanged += (_, _) =>
        {
            if (filling) return;
            if (select.SelectedIndex == 0) Change(cue.Path);
            else if (select.SelectedIndex == select.Items.Count - 1) Browse();
        };
        browse.Click += (_, _) => Browse();
        play.Click += (_, _) =>
        {
            bool playing = players.Values.Any(t => t.Preview && t.Cue == cue);
            StopPreview();
            if (!playing) Play(cue, preview: true);
        };
        play.IsEnabled = setting.Enabled;
        enabled.Click += (_, _) =>
        {
            setting.Enabled = play.IsEnabled = enabled.IsChecked == true;
            Update();
            if (setting.Enabled && cue.Key == "Spin" && spinning) Spin();
        };
        return row;
    }

    private static Grid Row(int height, params int[] widths)
    {
        var grid = new Grid { Height = height };
        foreach (var width in widths)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        return grid;
    }

    private static void Add(Grid row, UIElement child, int column)
    {
        Grid.SetColumn(child, column);
        row.Children.Add(child);
    }

    private static void VolumeControl(Grid row, int column, int value, Action<int> change)
    {
        var slider = new Slider { Maximum = 100, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        var percent = new TextBlock { Text = $"{value}%", TextAlignment = TextAlignment.Right };
        slider.ValueChanged += (_, _) =>
        {
            percent.Text = $"{slider.Value:0}%";
            change((int)slider.Value);
        };
        Add(row, slider, column);
        Add(row, percent, column + 1);
    }

    private static TextBlock Icon(string glyph) => new()
    {
        FontFamily = new FontFamily("Segoe MDL2 Assets"),
        FontSize = 23,
        Text = glyph
    };

    private static System.Windows.Shapes.Path Outline(string geometry) => new()
    {
        Data = Geometry.Parse(geometry),
        Stroke = Brushes.WhiteSmoke,
        StrokeThickness = 1.8,
        StrokeLineJoin = PenLineJoin.Round,
        Width = 24,
        Height = 24,
        Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Center
    };

    private static Border Divider()
    {
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "LineBrush");
        return line;
    }

    public void ShowSettings(Window owner)
    {
        var dialog = new Window
        {
            Title = "Звук",
            Owner = owner,
            Width = 1020,
            Height = 660,
            MinWidth = 850,
            MinHeight = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = owner.Background,
            Foreground = owner.Foreground
        };
        dialog.Content = new ScrollViewer { Content = CreateSettings(dialog), Padding = new Thickness(28), VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.ShowDialog();
    }
}
