using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Randomizer;

public partial class NumberField : UserControl
{
    public NumberField()
    {
        InitializeComponent();
        Input.TextChanged += (_, _) => Changed?.Invoke();
    }

    public event Action? Changed;
    public string Text { get => Input.Text; set => Input.Text = value; }
    public int Value => int.TryParse(Text, out var value) ? value : -1;
    public int Minimum { get; set; }
    public int Maximum { get; set; } = 999999999;
    public string Suffix { get => Unit.Text; set => Unit.Text = value; }
    public bool Horizontal
    {
        get => Minus.IsVisible;
        set
        {
            Minus.Visibility = Plus.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            Arrows.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Input.TextAlignment = value ? TextAlignment.Center : TextAlignment.Left;
            Input.Padding = value ? new Thickness(2) : new Thickness(9, 2, 2, 2);
        }
    }

    private void Adjust(int delta) => Text = Math.Clamp((long)Value + delta, Minimum, Maximum).ToString();
    private void Increase(object sender, RoutedEventArgs e) => Adjust(1);
    private void Decrease(object sender, RoutedEventArgs e) => Adjust(-1);

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            Adjust(e.Key == Key.Up ? 1 : -1);
            e.Handled = true;
        }
    }
}
