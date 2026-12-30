using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LiveBackdrop.App.UI;

/// <summary>
/// The Windows 11 look for WinForms: the system's icon font, its layer and card colours, the accent
/// colour, and a title bar that blends into the window. On Windows 10 the same calls fall back quietly.
/// </summary>
internal static class Fluent
{
    // ---- Colours (Windows 11 light theme) ----------------------------------

    /// <summary>The window's base layer: navigation pane, command bar and title bar.</summary>
    public static readonly Color Layer = Color.FromArgb(243, 243, 243);
    /// <summary>Content laid on the base layer (the preview's stage, a page of settings).</summary>
    public static readonly Color Content = Color.FromArgb(249, 249, 249);
    /// <summary>A settings card.</summary>
    public static readonly Color Card = Color.FromArgb(255, 255, 255);
    public static readonly Color CardBorder = Color.FromArgb(229, 229, 229);
    public static readonly Color Divider = Color.FromArgb(234, 234, 234);
    /// <summary>A navigation row under the pointer, and the one in use.</summary>
    public static readonly Color Hover = Color.FromArgb(234, 234, 234);
    public static readonly Color Selected = Color.FromArgb(230, 230, 230);
    public static readonly Color SecondaryText = Color.FromArgb(96, 96, 96);
    public static readonly Color Text = Color.FromArgb(26, 26, 26);
    public static readonly Color Critical = Color.FromArgb(196, 43, 28);

    /// <summary>The accent colour chosen in Windows Settings › Personalisation › Colours.</summary>
    public static Color Accent { get; } = ReadAccent();

    private static Color ReadAccent()
    {
        try
        {
            // Stored as 0xAABBGGRR.
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
            {
                var c = Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
                // Very light accents can't carry white text; use Windows' default blue then.
                return c.GetBrightness() > 0.75f ? Color.FromArgb(0, 95, 184) : c;
            }
        }
        catch (Exception) { }
        return Color.FromArgb(0, 95, 184);
    }

    // ---- Type ----------------------------------------------------------------

    private static readonly HashSet<string> Installed = new(new InstalledFontCollection().Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

    private static string Family(params string[] names) => names.FirstOrDefault(Installed.Contains) ?? (SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont).FontFamily.Name;

    /// <summary>A size meant for 100%, at the display scale this control is shown at.</summary>
    public static int Scaled(Control c, int size) => size * c.DeviceDpi / 96;

    /// <summary>Windows 11's text face (Segoe UI Variable), else Segoe UI.</summary>
    public static Font Body(float size = 9f, FontStyle style = FontStyle.Regular) => new(Family("Segoe UI Variable Text", "Segoe UI"), size, style);

    /// <summary>A heading: Segoe UI Variable Display Semibold where Windows has it.</summary>
    public static Font Heading(float size) => Installed.Contains("Segoe UI Variable Display Semib")
        ? new Font("Segoe UI Variable Display Semib", size)
        : new Font(Family("Segoe UI Variable Display", "Segoe UI Semibold", "Segoe UI"), size, FontStyle.Bold);

    /// <summary>The system icon font: Segoe Fluent Icons on Windows 11, Segoe MDL2 Assets on Windows 10.</summary>
    public static string IconFamily { get; } = Family("Segoe Fluent Icons", "Segoe MDL2 Assets");
    public static bool HasIconFont => Installed.Contains("Segoe Fluent Icons") || Installed.Contains("Segoe MDL2 Assets");

    // ---- Icons (code points shared by both icon fonts) --------------------------

    public const char Add = '\uE710', More = '\uE712', Settings = '\uE713', Video = '\uE714', Link = '\uE71B',
        Webcam = '\uE8B8', Photo = '\uE91B', Movie = '\uE8B2', Globe = '\uE774', Person = '\uE77B', Away = '\uE708', Hide = '\uED1A',
        Pane = '\uE90D', Colour = '\uE790', Camera = '\uE722', Account = '\uE910', Sliders = '\uE9E9', Help = '\uE897',
        Power = '\uE7E8', Network = '\uE968';

    private static readonly Dictionary<(char, int, int), Bitmap> Glyphs = new();

    /// <summary>One icon drawn into a bitmap, for a button's or a menu item's Image. Cached.</summary>
    public static Bitmap Glyph(char glyph, int px, Color colour)
    {
        if (Glyphs.TryGetValue((glyph, px, colour.ToArgb()), out var hit)) return hit;
        var bmp = new Bitmap(px, px);
        using (var g = Graphics.FromImage(bmp))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (HasIconFont)
            {
                using var font = new Font(IconFamily, px * 0.75f, GraphicsUnit.Pixel);
                TextRenderer.DrawText(g, glyph.ToString(), font, new Rectangle(0, 0, px, px), colour,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
        Glyphs[(glyph, px, colour.ToArgb())] = bmp;
        return bmp;
    }

    /// <summary>Draws an icon straight onto a surface, centred in <paramref name="box"/>.</summary>
    public static void DrawGlyph(Graphics g, char glyph, Rectangle box, float px, Color colour)
    {
        if (!HasIconFont) return;
        using var font = new Font(IconFamily, px, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, glyph.ToString(), font, box, colour,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    /// <summary>The colour a control is drawn on: its first parent that isn't transparent.</summary>
    public static Color Under(Control c)
    {
        var p = c.Parent;
        while (p is not null && p.BackColor.A < 255) p = p.Parent;
        return p?.BackColor ?? Layer;
    }

    // ---- Shapes -----------------------------------------------------------------

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRounded(Graphics g, Rectangle r, int radius, Color fill, Color? border = null)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Rounded(r, radius);
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        if (border is { } c) { using var pen = new Pen(c); g.DrawPath(pen, path); }
    }

    // ---- Window chrome ----------------------------------------------------------

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34, DWMWA_CAPTION_COLOR = 35;

    /// <summary>
    /// The title bar takes the window's layer colour, so it reads as one surface with the command bar under it
    /// (Windows 11; ignored on Windows 10). Corners are rounded as Windows 11 draws them.
    /// </summary>
    public static void BlendTitleBar(Form form, Color colour)
    {
        void Apply()
        {
            try
            {
                int bgr = colour.R | (colour.G << 8) | (colour.B << 16);
                DwmSetWindowAttribute(form.Handle, DWMWA_CAPTION_COLOR, ref bgr, sizeof(int));
                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(form.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch (Exception) { } // older Windows: the standard title bar stays
        }
        if (form.IsHandleCreated) Apply(); else form.HandleCreated += (_, _) => Apply();
    }
}

/// <summary>
/// A Windows 11 settings card: a white, rounded box on the page with a title above it, holding rows that
/// are split by hairlines. Rows with nothing to show hide themselves, so no empty gaps are left.
/// </summary>
internal sealed class Card : FlowLayoutPanel
{
    public Card()
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14, 8, 14, 8);
        Margin = new Padding(0, 0, 0, 4);
        BackColor = Fluent.Card;
        DoubleBuffered = true;
    }

    /// <summary>A status line in a card shows only while it has something to say, so it leaves no gap.</summary>
    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control is Label label and not LinkLabel)
        {
            void Fit() => label.Visible = !string.IsNullOrWhiteSpace(label.Text);
            label.TextChanged += (_, _) => Fit();
            Fit();
        }
    }

    /// <summary>A titled card: the title sits on the page above the box, as in Windows Settings.</summary>
    public static Control Group(string? title, string? note, params Control[] rows)
    {
        var card = new Card();
        foreach (var r in rows)
        {
            r.Margin = new Padding(0, 4, 0, 4);
            card.Controls.Add(r);
        }
        if (note is not null)
        {
            var hint = Ui.Hint(note);
            hint.Margin = new Padding(0, 6, 0, 4);
            card.Controls.Add(hint);
        }
        var block = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 14), BackColor = Color.Transparent,
        };
        if (title is not null)
        {
            var heading = new Label { Text = title, AutoSize = true, Font = Fluent.Body(9f, FontStyle.Bold), ForeColor = Fluent.Text, Margin = new Padding(2, 0, 0, 6) };
            block.Controls.Add(heading);
        }
        block.Controls.Add(card);
        return block;
    }

    /// <summary>
    /// Makes every card in <paramref name="column"/> <paramref name="width"/> wide, so their edges line up.
    /// Sliders, lists and text boxes stretch to the card; notes wrap at its edge.
    /// </summary>
    public static void FitColumn(Control column, int width)
    {
        if (width < 200) return;
        foreach (Control block in column.Controls)
            foreach (var card in block.Controls.OfType<Card>())
            {
                card.MinimumSize = card.MaximumSize = new Size(width, 0);
                int inner = width - card.Padding.Horizontal;
                foreach (Control row in card.Controls)
                {
                    // Fixed-height controls only get a width: a maximum with no height would squash them to nothing.
                    if (row is LabeledSlider or ComboBox or TextBox or ListBox) row.Width = Math.Min(inner, row is ComboBox ? 420 : inner);
                    else if (row.AutoSize) row.MaximumSize = new Size(inner, 0);
                }
            }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // The page shows at the corners; the card is drawn rounded over it.
        var under = Parent;
        while (under is not null && under.BackColor.A == 0) under = under.Parent;
        using (var page = new SolidBrush(under?.BackColor ?? Fluent.Content)) e.Graphics.FillRectangle(page, ClientRectangle);
        Fluent.FillRounded(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), 6, Fluent.Card, Fluent.CardBorder);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // Hairlines between the visible rows.
        using var pen = new Pen(Fluent.Divider);
        bool first = true;
        foreach (Control c in Controls)
        {
            if (!c.Visible) continue;
            // A grey note belongs to the row above it: no line between them.
            bool note = c is Label { ForeColor: var fc } && fc == SystemColors.GrayText;
            if (!first && !note)
            {
                int y = c.Top - c.Margin.Top;
                e.Graphics.DrawLine(pen, 0, y, Width, y);
            }
            first = false;
        }
    }
}
