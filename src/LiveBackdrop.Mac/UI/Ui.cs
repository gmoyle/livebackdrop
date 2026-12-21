using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LiveBackdrop.Mac.UI;

/// <summary>Small builders so the windows read like a list of what's on them.</summary>
internal static class Ui
{
    public static TextBlock Caption(string text) => new()
    {
        Text = text, FontWeight = FontWeight.SemiBold, FontSize = 13, Margin = new Thickness(0, 14, 0, 2),
    };

    public static TextBlock Hint(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 4),
    };

    public static TextBlock Text(string text = "") => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    public static StackPanel Column(params Control[] children)
    {
        var p = new StackPanel { Spacing = 4, Margin = new Thickness(14, 8, 14, 14) };
        p.Children.AddRange(children);
        return p;
    }

    public static StackPanel Row(params Control[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2) };
        p.Children.AddRange(children);
        return p;
    }

    public static Button Button(string text, Action onClick)
    {
        var b = new Button { Content = text };
        b.Click += (_, _) => onClick();
        return b;
    }

    public static CheckBox Check(string text) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } };

    public static ScrollViewer Scroll(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    public static void OnChecked(this CheckBox box, Action<bool> changed) => box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
}

/// <summary>A labelled slider with its value shown, on two compact rows.</summary>
internal sealed class LabeledSlider : Grid
{
    private readonly Slider _slider;
    private readonly TextBlock _value = new() { HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.7 };
    private readonly string _unit;

    public event Action? ValueChanged;

    public LabeledSlider(string label, int min, int max, string unit = "")
    {
        _unit = unit;
        RowDefinitions = new RowDefinitions("Auto,Auto");
        ColumnDefinitions = new ColumnDefinitions("*,Auto");
        Margin = new Thickness(0, 2);
        var name = new TextBlock { Text = label };
        _slider = new Slider { Minimum = min, Maximum = max, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, -6, 0, -6) };
        SetColumn(_value, 1);
        SetRow(_slider, 1);
        SetColumnSpan(_slider, 2);
        Children.Add(name);
        Children.Add(_value);
        Children.Add(_slider);
        _slider.ValueChanged += (_, _) => { Show(); ValueChanged?.Invoke(); };
        Show();
    }

    private void Show() => _value.Text = Value + _unit;

    public int Value
    {
        get => (int)Math.Round(_slider.Value);
        set => _slider.Value = value;
    }
}
