namespace LiveBackdrop.App.UI;

/// <summary>
/// LiveBackdrop's settings, in their own window as in Windows 11 Settings: the pages down the left
/// (General, Camera, Accounts, Advanced), the chosen page's name in large type, then its cards.
/// Things set once live here; what changes during a meeting stays in the main window.
/// Closing it hides it, so it reopens on the page it was left at.
/// </summary>
public sealed class SettingsForm : Form
{
    private static readonly (string Name, char Glyph)[] Pages =
    {
        ("General", Fluent.Settings), ("Camera", Fluent.Camera), ("Accounts", Fluent.Account), ("Advanced", Fluent.Sliders),
    };

    private readonly OptionsPanel _options;
    private readonly FlowLayoutPanel[] _pages;
    private readonly NavRow[] _nav;
    private readonly Label _heading = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 16) };
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Fluent.Content, Padding = new Padding(28, 0, 28, 20) };
    private readonly FlowLayoutPanel _body = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        BackColor = Fluent.Content, Location = new Point(28, 16), Margin = new Padding(0),
    };
    private bool _quitting;

    public int Page { get; private set; }

    public SettingsForm(OptionsPanel options)
    {
        _options = options;
        _options.Owner = this;
        Text = "LiveBackdrop settings";
        Icon = AppIcons.Idle;
        Font = Fluent.Body();
        BackColor = Fluent.Layer;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(940, work.Width), Math.Min(700, work.Height));
        MinimumSize = new Size(Math.Min(760, work.Width), Math.Min(520, work.Height));
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        KeyPreview = true;
        Fluent.BlendTitleBar(this, Fluent.Layer);

        _pages = new[] { options.General, options.Camera, options.Accounts, options.Advanced };

        // ---- The pages, down the left ----
        var nav = new StackList { Location = new Point(8, 56), AccessibleName = "Settings pages", AccessibleRole = AccessibleRole.PageTabList };
        _nav = new NavRow[Pages.Length];
        for (int i = 0; i < Pages.Length; i++)
        {
            int index = i;
            var row = new NavRow(Pages[i].Glyph, Pages[i].Name) { AccessibleName = Pages[i].Name, AccessibleRole = AccessibleRole.PageTab, Width = 232 };
            row.CheckedChanged += (_, _) => { if (row.Checked) ShowPage(index); };
            _nav[i] = row;
            nav.Controls.Add(row);
        }
        var title = new Label { Text = "Settings", AutoSize = true, Font = Fluent.Heading(11f), Location = new Point(18, 16), ForeColor = Fluent.Text };
        var side = new Panel { Dock = DockStyle.Left, Width = 256, BackColor = Fluent.Layer };
        side.Controls.Add(nav);
        side.Controls.Add(title);
        side.Resize += (_, _) => nav.FitTo(side.ClientSize.Width - 16);

        // ---- The page ----
        _heading.Font = Fluent.Heading(20f);
        _heading.ForeColor = Fluent.Text;
        _body.Controls.Add(_heading);
        _scroll.Controls.Add(_body);
        _scroll.Resize += (_, _) => FitPage();
        var content = new Panel { Dock = DockStyle.Fill, BackColor = Fluent.Content, Padding = new Padding(0, 12, 0, 0) };
        content.Controls.Add(_scroll);
        // Windows 11 lays the page on the base layer as a rounded sheet: a hairline marks its top-left edge.
        content.Paint += (_, e) => { using var pen = new Pen(Fluent.CardBorder); e.Graphics.DrawLine(pen, 0, 0, content.Width, 0); e.Graphics.DrawLine(pen, 0, 0, 0, content.Height); };

        Controls.Add(content);
        Controls.Add(side);
        ShowPage(0);
    }

    /// <summary>Shows a page: 0 General, 1 Camera, 2 Accounts, 3 Advanced.</summary>
    public void ShowPage(int page)
    {
        page = Math.Clamp(page, 0, _pages.Length - 1);
        Page = page;
        if (!_nav[page].Checked) _nav[page].Checked = true;
        _body.SuspendLayout();
        while (_body.Controls.Count > 1) _body.Controls.RemoveAt(1);
        _heading.Text = Pages[page].Name;
        _body.Controls.Add(_pages[page]);
        _body.ResumeLayout();
        _scroll.AutoScrollPosition = Point.Empty;
        FitPage();
    }

    /// <summary>Opens the window at <paramref name="page"/>, or where it was left.</summary>
    public void Open(int? page = null)
    {
        if (page is { } p) ShowPage(p);
        _options.LoadFromSettings();
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    /// <summary>Every card as wide as the page, so their edges line up and their notes wrap at the same place.</summary>
    private void FitPage() => Card.FitColumn(_pages[Page], Math.Max(320, _scroll.ClientSize.Width - _scroll.Padding.Horizontal - 4));

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { e.Handled = true; Hide(); return; }
        base.OnKeyDown(e);
    }

    /// <summary>Lets the window close for real when the app is quitting.</summary>
    public void Quit() { _quitting = true; Close(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
        base.OnFormClosing(e);
    }
}
