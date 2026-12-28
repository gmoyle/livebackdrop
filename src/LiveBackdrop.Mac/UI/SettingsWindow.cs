using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// LiveBackdrop's Settings window, opened with ⌘, (Apple's guidance for Mac settings): a toolbar of
/// panes that always shows which one is open, the window title naming that pane, no minimise or
/// zoom button, and the last pane restored when it opens again. Closing it only hides it.
/// </summary>
internal sealed class SettingsWindow : Window
{
    private readonly (string Name, string Symbol, Control Content)[] _panes;
    private readonly List<ToggleButton> _buttons = new();
    private readonly ContentControl _page = new();
    private int _index;

    public SettingsWindow(OptionsView options)
    {
        _panes = new (string, string, Control)[]
        {
            ("General", "gearshape", options.General),
            ("Camera", "video", options.Camera),
            ("Accounts", "person.crop.circle", options.Accounts),
            ("Advanced", "slider.horizontal.3", options.Advanced),
        };
        Width = 640;
        Height = 620;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.SystemChrome | Avalonia.Platform.ExtendClientAreaChromeHints.OSXThickTitleBar;
        ExtendClientAreaTitleBarHeightHint = 92;

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center, Resources = MacLook.ToolbarToggleColours() };
        for (int i = 0; i < _panes.Length; i++)
        {
            int index = i;
            var (name, symbol, _) = _panes[i];
            var button = new ToggleButton
            {
                Width = 78, Height = 54, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(7),
                Content = new StackPanel
                {
                    Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { new SymbolIcon(symbol, 20, 2) { HorizontalAlignment = HorizontalAlignment.Center }, new TextBlock { Text = name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center } },
                },
            };
            Ui.Name(button, name);
            Avalonia.Automation.AutomationProperties.SetControlTypeOverride(button, Avalonia.Automation.Peers.AutomationControlType.TabItem);
            button.Click += (_, _) => Show(index);
            _buttons.Add(button);
            strip.Children.Add(button);
        }

        // The title bar: the window's title over the pane buttons, drawn in the window's own toolbar area.
        var title = new TextBlock { FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 9, 0, 0) };
        title.Bind(TextBlock.TextProperty, this.GetObservable(TitleProperty));
        var bar = new Border
        {
            Height = 92, BorderThickness = new Thickness(0, 0, 0, 0.5),
            Child = new StackPanel { Spacing = 6, Children = { title, strip } },
        };
        bar.Bind(Border.BorderBrushProperty, bar.GetResourceObservable("LbHairline"));
        bar.Bind(Border.BackgroundProperty, bar.GetResourceObservable("LbInspector"));
        DockPanel.SetDock(bar, Dock.Top);

        Content = new DockPanel { Children = { bar, new ScrollViewer { Content = _page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
        Show(0);
    }

    /// <summary>Shows pane <paramref name="index"/> (General 0, Camera 1, Accounts 2, Advanced 3).</summary>
    public void Show(int index)
    {
        _index = Math.Clamp(index, 0, _panes.Length - 1);
        _page.Content = _panes[_index].Content;
        Title = _panes[_index].Name;
        for (int i = 0; i < _buttons.Count; i++)
        {
            _buttons[i].IsChecked = i == _index;
            _buttons[i].IsTabStop = i == _index;
        }
    }

    public int Pane => _index;

    /// <summary>Opens the window on the last pane used.</summary>
    public void Open()
    {
        Show();
        Activate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.W) { Hide(); e.Handled = true; return; }
        if (e.Key is Key.Left or Key.Right && e.Source is ToggleButton)
        {
            Show((_index + (e.Key == Key.Right ? 1 : -1) + _panes.Length) % _panes.Length);
            _buttons[_index].Focus(NavigationMethod.Directional);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        bool quitting = App.Quitting || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        if (!quitting) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }
}
