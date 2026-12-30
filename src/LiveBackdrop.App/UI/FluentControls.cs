using System.Drawing.Drawing2D;
using LiveBackdrop.Core.Config;

namespace LiveBackdrop.App.UI;

/// <summary>Draws Windows 11 command buttons: rounded, an icon then the label, the accent fill for the main action.</summary>
internal static class ButtonPainter
{
    public static Size Measure(Control c, char? glyph, bool iconOnly)
    {
        int text = iconOnly ? 0 : TextRenderer.MeasureText(c.Text, c.Font).Width;
        int icon = glyph is null ? 0 : 16;
        int gap = icon > 0 && text > 0 ? 8 : 0;
        return new Size(Math.Max(iconOnly ? 34 : 64, icon + gap + text + (iconOnly ? 18 : 24)), 32);
    }

    public static void Paint(Graphics g, Control c, char? glyph, bool iconOnly, bool filled, bool hot, bool pressed, bool focused)
    {
        g.Clear(Fluent.Under(c));
        var r = new Rectangle(0, 0, c.Width - 1, c.Height - 1);
        Color fill, border, ink;
        if (!c.Enabled) { fill = Color.FromArgb(245, 245, 245); border = Fluent.CardBorder; ink = Color.FromArgb(160, 160, 160); }
        else if (filled)
        {
            fill = pressed ? ControlPaint.Dark(Fluent.Accent, 0.1f) : hot ? ControlPaint.Light(Fluent.Accent, 0.15f) : Fluent.Accent;
            border = fill;
            ink = Color.White;
        }
        else
        {
            fill = pressed ? Color.FromArgb(245, 245, 245) : hot ? Color.FromArgb(250, 250, 250) : Color.White;
            border = Fluent.CardBorder;
            ink = Fluent.Text;
        }
        Fluent.FillRounded(g, r, 4, fill, border);
        int textWidth = iconOnly ? 0 : TextRenderer.MeasureText(c.Text, c.Font).Width;
        int icon = glyph is null ? 0 : 16, gap = icon > 0 && textWidth > 0 ? 8 : 0;
        int x = (c.Width - (icon + gap + textWidth)) / 2;
        if (glyph is { } gl) Fluent.DrawGlyph(g, gl, new Rectangle(x, (c.Height - 16) / 2, 16, 16), 14, ink);
        if (!iconOnly)
            TextRenderer.DrawText(g, c.Text, c.Font, new Rectangle(x + icon + gap, 0, textWidth + 2, c.Height), ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        if (focused)
        {
            using var pen = new Pen(Fluent.Text, 2) { Alignment = PenAlignment.Inset };
            using var path = Fluent.Rounded(new Rectangle(1, 1, c.Width - 3, c.Height - 3), 4);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>A Windows 11 command button. <see cref="Accent"/> marks the window's main action.</summary>
internal sealed class FluentButton : Button
{
    private bool _hot, _pressed, _iconOnly, _accent;
    private char? _glyph;
    public char? Glyph { get => _glyph; set { _glyph = value; Size = GetPreferredSize(Size.Empty); Invalidate(); } }
    public bool Accent { get => _accent; set { _accent = value; Invalidate(); } }
    /// <summary>Shows only the icon; the text is still the button's name for screen readers.</summary>
    public bool IconOnly { get => _iconOnly; set { _iconOnly = value; Size = GetPreferredSize(Size.Empty); Invalidate(); } }

    public FluentButton(string text, char? glyph = null)
    {
        Text = text;
        Glyph = glyph;
        Font = Fluent.Body();
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Default;
        Margin = new Padding(4, 0, 0, 0);
        Size = GetPreferredSize(Size.Empty);
    }

    public override Size GetPreferredSize(Size proposedSize) => ButtonPainter.Measure(this, Glyph, IconOnly);
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Size = GetPreferredSize(Size.Empty); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e) =>
        ButtonPainter.Paint(e.Graphics, this, Glyph, IconOnly, Accent, _hot, _pressed, Focused && ShowFocusCues);
}

/// <summary>A command-bar toggle (Cut me out, the Look pane): drawn filled with the accent while on.</summary>
internal sealed class FluentToggle : CheckBox
{
    private bool _hot, _pressed, _iconOnly;
    private char? _glyph;
    public char? Glyph { get => _glyph; set { _glyph = value; Size = GetPreferredSize(Size.Empty); Invalidate(); } }
    public bool IconOnly { get => _iconOnly; set { _iconOnly = value; Size = GetPreferredSize(Size.Empty); Invalidate(); } }

    public FluentToggle(string text, char? glyph = null)
    {
        Text = text;
        Glyph = glyph;
        Appearance = Appearance.Button;
        Font = Fluent.Body();
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Margin = new Padding(4, 0, 0, 0);
        AutoSize = false;
        Size = GetPreferredSize(Size.Empty);
    }

    public override Size GetPreferredSize(Size proposedSize) => ButtonPainter.Measure(this, Glyph, IconOnly);
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Size = GetPreferredSize(Size.Empty); Invalidate(); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e) =>
        ButtonPainter.Paint(e.Graphics, this, Glyph, IconOnly, Checked, _hot, _pressed, Focused && ShowFocusCues);
}

/// <summary>
/// One row of the navigation pane, as in Windows Settings or Photos: a small picture, a name, a line
/// under it, and a shortcut or badge at the end. It is a radio button, so the arrow keys move between rows
/// and screen readers say which is in use; the one in use gets the pill in the accent colour. Its menu opens
/// from the "…" that appears on hover, a right-click, Shift+F10 or the menu key.
/// </summary>
internal sealed class NavRow : RadioButton
{
    private bool _hot, _moreHot, _downOnMore;
    public char Glyph { get; set; }
    public Image? Thumbnail { get; set; }
    public string Title { get; set; }
    public string? Subtitle { get; set; }
    public string? Trailing { get; set; }
    public string? Badge { get; set; }

    public NavRow(char glyph, string title, string? subtitle = null)
    {
        Glyph = glyph;
        Title = title;
        Subtitle = subtitle;
        Text = title;
        Font = Fluent.Body();
        AutoSize = false;
        Height = subtitle is null ? 36 : 44;
        Margin = new Padding(4, 1, 4, 1);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    // Names wrap, also inside a long address; they're never cut off.
    private const TextFormatFlags Wrapped = TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
    private const int TextLeft = 54;

    /// <summary>The space kept at the end for the "…", the badge or the shortcut, so hovering doesn't rewrap the name.</summary>
    private int EndRoom()
    {
        int end = 10;
        if (Badge is not null) { using var f = Fluent.Body(7f, FontStyle.Bold); end += TextRenderer.MeasureText(Badge.ToUpperInvariant(), f).Width + 12; }
        else if (Trailing is not null) { using var f = Fluent.Body(8f); end += TextRenderer.MeasureText(Trailing, f).Width + 8; }
        return Math.Max(end, ContextMenuStrip is not null ? 38 : 0);
    }

    private (int Width, int Title, int Subtitle) Measure(int rowWidth)
    {
        int width = Math.Max(10, rowWidth - TextLeft - EndRoom());
        var room = new Size(width, int.MaxValue);
        int title = TextRenderer.MeasureText(Title, Font, room, Wrapped).Height;
        if (string.IsNullOrEmpty(Subtitle)) return (width, title, 0);
        using var small = Fluent.Body(8f);
        return (width, title, TextRenderer.MeasureText(Subtitle, small, room, Wrapped).Height);
    }

    private int HeightFor(int rowWidth)
    {
        var (_, title, subtitle) = Measure(rowWidth);
        return Math.Max(Subtitle is null ? 36 : 44, title + subtitle + 10);
    }

    // As tall as its text needs at whatever width it's given.
    protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified) =>
        base.SetBoundsCore(x, y, width, Title is null ? height : HeightFor(width), specified | BoundsSpecified.Height);
    protected override void OnParentChanged(EventArgs e) { base.OnParentChanged(e); Height = HeightFor(Width); }
    protected override void OnContextMenuStripChanged(EventArgs e) { base.OnContextMenuStripChanged(e); Height = HeightFor(Width); }

    private Rectangle MoreBox => new(Width - 34, (Height - 26) / 2, 28, 26);
    private bool ShowMore => ContextMenuStrip is not null && (_hot || (Focused && ShowFocusCues));

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = _moreHot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool over = ShowMore && MoreBox.Contains(e.Location);
        if (over != _moreHot) { _moreHot = over; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        _downOnMore = e.Button == MouseButtons.Left && ShowMore && MoreBox.Contains(e.Location);
        base.OnMouseDown(e);
    }
    protected override void OnClick(EventArgs e)
    {
        // The "…" opens the menu without switching to this row.
        if (_downOnMore) { _downOnMore = false; ContextMenuStrip?.Show(this, new Point(MoreBox.Left, MoreBox.Bottom)); return; }
        base.OnClick(e);
    }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Fluent.Under(this));
        var box = new Rectangle(0, 0, Width - 1, Height - 1);
        if (Checked || _hot) Fluent.FillRounded(g, box, 4, Checked ? Fluent.Selected : Fluent.Hover);
        if (Checked)
        {
            // Windows 11's selection pill.
            Fluent.FillRounded(g, new Rectangle(0, Height / 2 - 8, 3, 16), 1, Fluent.Accent);
        }

        // The picture: a thumbnail, or the kind's icon in a small tile.
        var tile = new Rectangle(10, (Height - 24) / 2, 34, 24);
        if (Thumbnail is not null)
        {
            using var clip = Fluent.Rounded(tile, 4);
            var state = g.Save();
            g.SetClip(clip);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var src = Thumbnail.Size;
            float scale = Math.Max(tile.Width / (float)src.Width, tile.Height / (float)src.Height);
            var w = (int)(src.Width * scale); var h = (int)(src.Height * scale);
            g.DrawImage(Thumbnail, tile.X + (tile.Width - w) / 2, tile.Y + (tile.Height - h) / 2, w, h);
            g.Restore(state);
        }
        else
        {
            Fluent.FillRounded(g, tile, 4, Checked ? Color.White : Color.FromArgb(232, 232, 232));
            Fluent.DrawGlyph(g, Glyph, tile, 14, Fluent.Text);
        }

        // At the end: the "…" on hover, else the badge or the shortcut.
        int right = Width - 10;
        if (ShowMore)
        {
            if (_moreHot) Fluent.FillRounded(g, MoreBox, 4, Color.FromArgb(220, 220, 220));
            Fluent.DrawGlyph(g, Fluent.More, MoreBox, 14, Fluent.Text);
        }
        else if (Badge is not null)
        {
            using var small = Fluent.Body(7f, FontStyle.Bold);
            var size = TextRenderer.MeasureText(Badge.ToUpperInvariant(), small);
            var pill = new Rectangle(right - size.Width - 6, (Height - 16) / 2, size.Width + 6, 16);
            Fluent.FillRounded(g, pill, 8, Fluent.Accent);
            TextRenderer.DrawText(g, Badge.ToUpperInvariant(), small, pill, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else if (Trailing is not null)
        {
            using var small = Fluent.Body(8f);
            var size = TextRenderer.MeasureText(Trailing, small);
            TextRenderer.DrawText(g, Trailing, small, new Rectangle(right - size.Width, 0, size.Width, Height), Fluent.SecondaryText,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }

        // The name, and the line under it, on as many lines as they need.
        const int x = TextLeft;
        var (width, lineH, subH) = Measure(Width);
        int top = (Height - lineH - subH) / 2;
        TextRenderer.DrawText(g, Title, Font, new Rectangle(x, top, width, lineH), Enabled ? Fluent.Text : Fluent.SecondaryText, Wrapped); // grey when it can't be chosen
        if (subH > 0)
        {
            using var small = Fluent.Body(8f);
            TextRenderer.DrawText(g, Subtitle, small, new Rectangle(x, top + lineH, width, subH), Fluent.SecondaryText, Wrapped);
        }

        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(Fluent.Text, 2) { Alignment = PenAlignment.Inset };
            using var path = Fluent.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 4);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.DrawPath(pen, path);
        }
    }

    /// <summary>The icon for a kind of source; null is the built-in gradient.</summary>
    public static char GlyphFor(CameraDefinition? c) => c?.Kind switch
    {
        null => Fluent.Colour,
        CameraKind.LocalDevice or CameraKind.WindowsCamera or CameraKind.MacCamera => Fluent.Webcam,
        CameraKind.Wyze => Fluent.Video,
        CameraKind.Rtsp when string.Equals(c.Origin, "ONVIF", StringComparison.OrdinalIgnoreCase) => Fluent.Video,
        CameraKind.Rtsp or CameraKind.Http => Fluent.Link,
        CameraKind.File => Sources.IsPicture(c.Address) ? Fluent.Photo : Fluent.Movie,
        _ => Fluent.Video,
    };

    private static readonly Dictionary<string, (DateTime, Image?)> Thumbs = new();

    /// <summary>A small thumbnail of a picture background, decoded once per change of the file; null for anything else.</summary>
    public static Image? ThumbnailFor(CameraDefinition? c)
    {
        if (c is not { Kind: CameraKind.File } || !Sources.IsPicture(c.Address) || !File.Exists(c.Address)) return null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(c.Address);
            if (Thumbs.TryGetValue(c.Address, out var hit) && hit.Item1 == stamp) return hit.Item2;
            using var full = Image.FromFile(c.Address);
            var h = Math.Max(1, full.Height * 96 / Math.Max(1, full.Width));
            var small = new Bitmap(full, new Size(96, h));
            Thumbs[c.Address] = (stamp, small);
            return small;
        }
        catch (Exception) { return null; } // unreadable, or a format Windows can't decode: the icon stands in
    }
}

/// <summary>A section of the navigation pane: its name, and a + button to add to it.</summary>
internal sealed class NavHeader : Panel
{
    public FluentButton AddButton { get; }

    public NavHeader(string text, string addName, Action add)
    {
        Height = 36;
        Margin = new Padding(4, 10, 4, 0);
        BackColor = Color.Transparent;
        var label = new Label { Text = text, AutoSize = true, Font = Fluent.Body(9f, FontStyle.Bold), ForeColor = Fluent.Text, Location = new Point(10, 10) };
        AddButton = new FluentButton(addName, Fluent.Add) { IconOnly = true, Anchor = AnchorStyles.Top | AnchorStyles.Right, AccessibleName = addName };
        AddButton.Size = new Size(30, 28);
        AddButton.Click += (_, _) => add();
        Controls.Add(label);
        Controls.Add(AddButton);
        Resize += (_, _) => AddButton.Location = new Point(Width - AddButton.Width - 4, (Height - AddButton.Height) / 2);
    }
}

/// <summary>A vertical list of rows that keeps every row as wide as itself.</summary>
internal sealed class StackList : FlowLayoutPanel
{
    public StackList()
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0);
        Padding = new Padding(0);
    }

    public void FitTo(int width)
    {
        foreach (Control c in Controls) c.Width = Math.Max(40, width - c.Margin.Horizontal);
    }
}
