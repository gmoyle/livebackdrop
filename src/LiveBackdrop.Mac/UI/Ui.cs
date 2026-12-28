using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Styling;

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

    /// <summary>Controls side by side; when the panel is too narrow they move onto the next line instead of being cut off.</summary>
    public static WrapPanel Row(params Control[] children)
    {
        var p = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(0, 2) };
        foreach (var c in children)
        {
            // A text in a row is a label beside a control: centre it on the control's line.
            if (c is TextBlock t && t.VerticalAlignment == VerticalAlignment.Stretch) t.VerticalAlignment = VerticalAlignment.Center;
            p.Children.Add(c);
        }
        return p;
    }

    public static Button Button(string text, Action onClick)
    {
        var b = new Button { Content = text };
        Name(b, text.TrimEnd('…'));
        b.Click += (_, _) => onClick();
        return b;
    }

    public static CheckBox Check(string text)
    {
        var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } };
        Name(box, text);
        return box;
    }

    /// <summary>What VoiceOver reads for a control whose visible label is a separate text block, or none.</summary>
    public static T Name<T>(T control, string name) where T : Control
    {
        AutomationProperties.SetName(control, name);
        return control;
    }

    private static bool Dark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>Problem text, readable on the light and the dark window background.</summary>
    public static IBrush Problem => new SolidColorBrush(Dark ? Color.FromRgb(255, 138, 128) : Color.FromRgb(178, 34, 34));

    /// <summary>Success text, readable on the light and the dark window background.</summary>
    public static IBrush Success => new SolidColorBrush(Dark ? Color.FromRgb(124, 214, 124) : Color.FromRgb(26, 112, 26));

    public static ScrollViewer Scroll(Control content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
    };

    /// <summary>
    /// A grouped box of settings, as in System Settings: an optional small heading, then the rows
    /// in one rounded panel with hairlines between them, and an optional note under it.
    /// </summary>
    public static Control Group(string? title, string? note, params Control[] rows)
    {
        var panel = new StackPanel();
        var frames = new List<(Border Frame, Control Child)>();
        foreach (var child in rows)
        {
            var frame = new Border { Padding = new Thickness(12, 8), Child = child };
            frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("LbHairline"));
            frames.Add((frame, child));
            panel.Children.Add(frame);
        }
        var box = new Border { CornerRadius = new CornerRadius(9), Child = panel, ClipToBounds = true };
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("LbGroupFill"));
        var outer = new StackPanel { Spacing = 5, Margin = new Thickness(0, 0, 0, 14) };
        if (title is not null) outer.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeight.SemiBold, Opacity = 0.65, Margin = new Thickness(4, 0) });
        outer.Children.Add(box);
        if (note is not null) outer.Children.Add(new TextBlock { Text = note, FontSize = 11, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0) });

        // A row whose control is hidden, or is text with nothing to say yet, takes no room; the
        // dividers go between the rows that show.
        void Refresh()
        {
            Control? last = null;
            foreach (var (frame, child) in frames)
            {
                frame.IsVisible = HasContent(child);
                frame.BorderThickness = new Thickness(0, 0, 0, 0.5);
                if (frame.IsVisible) last = frame;
            }
            if (last is Border b) b.BorderThickness = default;
        }
        foreach (var (_, child) in frames) Watch(child, Refresh);
        Refresh();
        return outer;
    }

    private static bool HasContent(Control c) => c.IsVisible && c switch
    {
        TextBlock t => !string.IsNullOrWhiteSpace(t.Text),
        Panel p => p.Children.Any(HasContent),
        _ => true,
    };

    private static void Watch(Control c, Action changed)
    {
        c.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty || e.Property == TextBlock.TextProperty) changed(); };
        if (c is Panel p) foreach (var child in p.Children) Watch(child, changed);
    }

    /// <summary>A row with a label on the left and a control on the right, as in a settings group.</summary>
    public static Control LabeledRow(string label, Control control)
    {
        var row = new DockPanel { LastChildFill = true };
        control.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) });
        Name(control, label);
        return row;
    }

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
        AutomationProperties.SetName(_slider, label);
        AutomationProperties.SetLabeledBy(_slider, name);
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
