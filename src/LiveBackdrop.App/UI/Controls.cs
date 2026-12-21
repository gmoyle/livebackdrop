namespace LiveBackdrop.App.UI;

/// <summary>Small layout helpers so the forms stay readable without a designer file.</summary>
internal static class Ui
{
    public static Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, Margin = new Padding(0, 10, 0, 2),
        Font = new Font(SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont, FontStyle.Bold),
    };

    public static Label Hint(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 4), MaximumSize = new Size(330, 0),
    };

    public static FlowLayoutPanel Column() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Dock = DockStyle.Fill, Padding = new Padding(10),
    };

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        p.Controls.AddRange(controls);
        return p;
    }
}

/// <summary>A labelled slider: "Background blur 15%".</summary>
internal sealed class LabeledSlider : UserControl
{
    private readonly Label _label = new() { AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
    private readonly TrackBar _bar;
    private readonly string _caption;
    private readonly string _suffix;
    private bool _signed;

    public event EventHandler? ValueChanged;

    public LabeledSlider(string caption, int min, int max, string suffix = "")
    {
        _caption = caption;
        _suffix = suffix;
        _signed = min < 0;
        _bar = new TrackBar
        {
            Minimum = min, Maximum = max, TickStyle = TickStyle.None, Width = 320, AutoSize = false, Height = 30,
            SmallChange = 1, LargeChange = Math.Max(1, (max - min) / 10),
        };
        _bar.ValueChanged += (_, _) => { UpdateLabel(); ValueChanged?.Invoke(this, EventArgs.Empty); };
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.Add(_label);
        panel.Controls.Add(_bar);
        Controls.Add(panel);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0, 0, 0, 2);
        UpdateLabel();
    }

    public int Value
    {
        get => _bar.Value;
        set => _bar.Value = Math.Clamp(value, _bar.Minimum, _bar.Maximum);
    }

    private void UpdateLabel() =>
        _label.Text = $"{_caption}  {(_signed && _bar.Value > 0 ? "+" : "")}{_bar.Value}{_suffix}";
}
