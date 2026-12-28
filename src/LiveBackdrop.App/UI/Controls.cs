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

    /// <summary>A one-line text prompt. Returns null when cancelled.</summary>
    public static string? Prompt(IWin32Window owner, string title, string label, string value)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12),
        };
        var box = new TextBox { Text = value, Width = 280, AccessibleName = label.TrimEnd(':') };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
        col.Controls.Add(new Label { Text = label, AutoSize = true });
        col.Controls.Add(box);
        col.Controls.Add(Row(ok, cancel));
        f.Controls.Add(col);
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }

    /// <summary>A card row: a name, then the controls it names ("Quality  [Balanced ▾]").</summary>
    public static FlowLayoutPanel Labeled(string label, params Control[] controls)
    {
        var name = new Label { Text = label, AutoSize = true, MinimumSize = new Size(90, 0), Margin = new Padding(0, 6, 12, 0) };
        return Row(new Control[] { name }.Concat(controls).ToArray());
    }

    public static FlowLayoutPanel Row(params Control[] controls)
    {
        // GrowAndShrink: the default (GrowOnly) keeps a flow panel at least its 100 px default height.
        var p = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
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
        _bar.AccessibleName = caption; // screen readers read the name, then the value
        _bar.ValueChanged += (_, _) => { UpdateLabel(); ValueChanged?.Invoke(this, EventArgs.Empty); };
        // Fixed layout: AutoSize user controls in a flow panel came out far too tall on some systems.
        _label.Location = new Point(0, 4);
        Controls.Add(_label);
        Controls.Add(_bar);
        AutoScaleMode = AutoScaleMode.None;
        Margin = new Padding(0, 0, 0, 2);
        UpdateLabel();
        int labelHeight = _label.PreferredHeight;
        _bar.Location = new Point(0, 4 + labelHeight);
        Size = new Size(_bar.Width, 4 + labelHeight + _bar.Height);
    }

    /// <summary>The slider stretches with the row (a card makes its rows as wide as itself).</summary>
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_bar is not null && _bar.Width != Width) _bar.Width = Width;
    }

    public int Value
    {
        get => _bar.Value;
        set => _bar.Value = Math.Clamp(value, _bar.Minimum, _bar.Maximum);
    }

    private void UpdateLabel() =>
        _label.Text = $"{_caption}  {(_signed && _bar.Value > 0 ? "+" : "")}{_bar.Value}{_suffix}";
}
