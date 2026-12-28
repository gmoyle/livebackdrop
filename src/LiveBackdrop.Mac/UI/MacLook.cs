using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// Makes the Fluent controls look at home on a Mac: compact sizes, 13-point text, the window, push
/// button, pop-up and field colours of macOS in Light and Dark, flat disclosure sections, and a
/// segmented control in place of Windows-style tabs. Fluent stays underneath for behaviour and
/// accessibility; only its own resource keys and a few setters are overridden.
/// </summary>
internal static class MacLook
{
    /// <summary>The theme the app (and its tests) use: Fluent, compact, with the Mac layer on top.</summary>
    public static void Apply(Application app)
    {
        app.Styles.Add(new FluentTheme { DensityStyle = DensityStyle.Compact });
        app.Resources.MergedDictionaries.Add(Resources());
        app.Styles.Add(Styles());
    }

    private static SolidColorBrush B(uint argb) => new(Color.FromUInt32(argb));

    private static ResourceDictionary Resources()
    {
        var shared = new ResourceDictionary
        {
            ["ControlContentThemeFontSize"] = 13.0,
            ["ControlCornerRadius"] = new CornerRadius(5),
            ["ButtonPadding"] = new Thickness(12, 3, 12, 4),
            ["ButtonBorderThemeThickness"] = new Thickness(1),
            ["ExpanderHeaderBorderThickness"] = new Thickness(0),
            ["ExpanderContentDownBorderThickness"] = new Thickness(0),
            ["ExpanderHeaderPadding"] = new Thickness(0, 0, 8, 0),
            ["ExpanderContentPadding"] = new Thickness(0),
            // The Mac slider: a thin track and a round knob.
            ["SliderTrackThemeHeight"] = 4.0,
            ["SliderHorizontalThumbWidth"] = 18.0,
            ["SliderHorizontalThumbHeight"] = 18.0,
            ["SliderThumbCornerRadius"] = new CornerRadius(9),
        };
        shared.ThemeDictionaries[ThemeVariant.Light] = Colours(dark: false);
        shared.ThemeDictionaries[ThemeVariant.Dark] = Colours(dark: true);
        return shared;
    }

    /// <summary>macOS's own colours (window background, push buttons, fields), close to AppKit's.</summary>
    private static ResourceDictionary Colours(bool dark)
    {
        uint window = dark ? 0xFF1E1E1Eu : 0xFFECECECu;
        uint button = dark ? 0xFF4A4A4Du : 0xFFFFFFFFu;
        uint buttonHover = dark ? 0xFF545457u : 0xFFF9F9F9u;
        uint buttonPressed = dark ? 0xFF606063u : 0xFFE4E4E4u;
        uint border = dark ? 0xFF5C5C5Fu : 0xFFC6C6C6u;
        uint text = dark ? 0xFFF2F2F7u : 0xFF1D1D1Fu;
        uint disabledFill = dark ? 0xFF2C2C2Eu : 0xFFF3F3F3u;
        uint disabledText = dark ? 0xFF6E6E73u : 0xFFA6A6A6u;
        uint field = dark ? 0xFF2A2A2Cu : 0xFFFFFFFFu;
        var d = new ResourceDictionary
        {
            // Grouped settings boxes and their dividers (System Settings style), the sidebar and the inspector.
            ["LbGroupFill"] = B(dark ? 0xFF2C2C2Eu : 0xFFFFFFFFu),
            ["LbHairline"] = B(dark ? 0x1FFFFFFFu : 0x1A000000u),
            ["LbSidebar"] = B(dark ? 0xC82C2C30u : 0xC8E8E8EBu),
            ["LbInspector"] = B(dark ? 0xFF232325u : 0xFFF2F2F4u),
            ["LbStage"] = B(dark ? 0xFF1E1E20u : 0xFFFAFAFAu),
            ["LbSelection"] = B(dark ? 0xFF0A5AD6u : 0xFF0A64DCu),
            ["LbRowHover"] = B(dark ? 0x14FFFFFFu : 0x0F000000u),
            ["LbSecondaryText"] = B(dark ? 0xFF98989Du : 0xFF6E6E73u),
            ["LbAccent"] = B(dark ? 0xFF0A84FFu : 0xFF007AFFu),
            ["SystemRegionBrush"] = B(window),
            ["SystemRegionColor"] = Color.FromUInt32(window),
        };
        foreach (var kind in new[] { "Button", "ComboBox" })
        {
            d[kind + "Background"] = B(button);
            d[kind + "BackgroundPointerOver"] = B(buttonHover);
            d[kind + "BackgroundPressed"] = B(buttonPressed);
            d[kind + "BackgroundDisabled"] = B(disabledFill);
            d[kind + "BorderBrush"] = B(border);
            d[kind + "BorderBrushPointerOver"] = B(border);
            d[kind + "BorderBrushPressed"] = B(border);
            d[kind + "BorderBrushDisabled"] = B(dark ? 0xFF3A3A3Cu : 0xFFDADADAu);
            d[kind + "ForegroundDisabled"] = B(disabledText);
        }
        foreach (var state in new[] { "", "PointerOver", "Pressed" }) d["ButtonForeground" + state] = B(text);
        d["ComboBoxForeground"] = B(text);
        d["ComboBoxDropDownBackground"] = B(dark ? 0xFF2C2C2Eu : 0xFFF6F6F6u);
        d["ComboBoxDropDownBorderBrush"] = B(border);
        foreach (var state in new[] { "", "PointerOver", "Focused" }) d["TextControlBackground" + state] = B(field);
        d["TextControlBorderBrush"] = B(border);
        d["TextControlBorderBrushPointerOver"] = B(border);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            d["ExpanderHeaderBackground" + state] = Brushes.Transparent;
            d["ExpanderHeaderBorderBrush" + state] = Brushes.Transparent;
        }
        // Slider: a white (Dark: light grey) knob, the accent left of it, a grey track right of it.
        uint knob = dark ? 0xFFD0D0D5u : 0xFFFFFFFFu;
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            d["SliderThumbBackground" + state] = B(state == "Pressed" ? (dark ? 0xFFBDBDC2u : 0xFFF0F0F0u) : knob);
            d["SliderTrackFill" + state] = B(dark ? 0xFF48484Au : 0xFFD1D1D6u);
        }
        // Check box: a white (Dark: grey) field with a thin border until ticked; ticked keeps the accent.
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            d["CheckBoxCheckBackgroundFillUnchecked" + state] = B(dark ? 0xFF3A3A3Cu : 0xFFFFFFFFu);
            d["CheckBoxCheckBackgroundStrokeUnchecked" + state] = B(dark ? 0xFF6A6A6Eu : 0xFFB5B5B5u);
        }
        d["ExpanderContentBackground"] = Brushes.Transparent;
        d["ExpanderContentBorderBrush"] = Brushes.Transparent;
        return d;
    }

    private static Styles Styles() => new()
    {
        // 13 points is the Mac's body size; Fluent's is 14.
        new Style(x => x.Is<Window>()) { Setters = { new Setter(TemplatedControl.FontSizeProperty, 13.0) } },
        new Style(x => x.OfType<Button>()) { Setters = { new Setter(Layoutable.MinHeightProperty, 24.0) } },
        // The knob gets the hairline edge a Mac slider knob has, so a white knob shows on a light window.
        new Style(x => x.OfType<Slider>().Template().OfType<Thumb>())
        {
            Setters = { new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)), new Setter(TemplatedControl.BorderBrushProperty, B(0x33000000)) },
        },
        // Fluent's knob template ignores the Thumb's border, so the edge and a soft shadow go on the knob itself.
        new Style(x => x.OfType<Slider>().Template().OfType<Thumb>().Template().OfType<Border>())
        {
            Setters =
            {
                new Setter(Border.BorderThicknessProperty, new Thickness(0.5)), new Setter(Border.BorderBrushProperty, B(0x40000000)),
                new Setter(Border.BoxShadowProperty, BoxShadows.Parse("0 1 2 0 #40000000")),
            },
        },
        // Sections open like a Mac disclosure: a small triangle before the title, no box, no chevron on the right.
        new Style(x => x.OfType<Expander>().Template().OfType<ToggleButton>().Template().Name("ExpandCollapseChevronBorder"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        },
        new Style(x => x.OfType<Expander>())
        {
            Setters = { new Setter(HeaderedContentControl.HeaderTemplateProperty, DisclosureHeader) },
        },
        // A TabControl drawn as a segmented control hides its own strip (see Segmented).
        new Style(x => x.OfType<TabControl>().Class("segmented").Template().Name("PART_ItemsPresenter"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) },
        },
    };

    private static readonly IValueConverter Turned = new FuncValueConverter<bool, ITransform>(open => new RotateTransform(open ? 90 : 0));

    /// <summary>"▸ Empty room · 2 pictures": a drawn triangle that turns down when the section is open, and the title.</summary>
    private static readonly IDataTemplate DisclosureHeader = new FuncDataTemplate<object?>((header, _) =>
    {
        var triangle = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 0,0 L 6,4.5 L 0,9 Z"), Width = 6, Height = 9, Stretch = Stretch.None,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0), Opacity = 0.75,
        };
        triangle.Bind(Shape.FillProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(Expander) } });
        triangle.Bind(Visual.RenderTransformProperty,
            new Binding("IsExpanded") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(Expander) }, Converter = Turned });
        var title = new TextBlock { FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.Bind(TextBlock.TextProperty, new Binding());
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { triangle, title } };
    }, supportsRecycling: false);

    /// <summary>
    /// A Mac segmented control ("Main camera | Background | Look | Settings") that drives
    /// <paramref name="tabs"/>, whose own Windows-style strip is hidden. Tab, arrow keys and
    /// VoiceOver work on the segments; the TabControl still holds the pages.
    /// </summary>
    public static Control Segmented(TabControl tabs)
    {
        tabs.Classes.Add("segmented");
        var headers = tabs.Items.OfType<TabItem>().Select(t => t.Header as string ?? "").ToList();
        var row = new Avalonia.Controls.Primitives.UniformGrid { Rows = 1 };
        var segments = new List<ToggleButton>();
        for (int i = 0; i < headers.Count; i++)
        {
            int index = i;
            var seg = new ToggleButton
            {
                Content = headers[i], HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(6, 2, 6, 3), MinHeight = 22, CornerRadius = new CornerRadius(5), FontSize = 13, BorderThickness = new Thickness(0),
            };
            Ui.Name(seg, headers[i]);
            // VoiceOver: a tab in a tab group ("Background, tab, 2 of 4"), not a toggle button.
            Avalonia.Automation.AutomationProperties.SetControlTypeOverride(seg, Avalonia.Automation.Peers.AutomationControlType.TabItem);
            seg.Click += (_, _) => { tabs.SelectedIndex = index; seg.IsChecked = true; };
            segments.Add(seg);
            row.Children.Add(seg);
        }
        // Like tabs on a Mac: one Tab stop (the selected segment), the arrow keys move between pages.
        void Sync()
        {
            for (int i = 0; i < segments.Count; i++)
            {
                segments[i].IsChecked = i == tabs.SelectedIndex;
                segments[i].IsTabStop = i == tabs.SelectedIndex;
            }
        }
        row.KeyDown += (_, e) =>
        {
            int step = e.Key switch { Avalonia.Input.Key.Left or Avalonia.Input.Key.Up => -1, Avalonia.Input.Key.Right or Avalonia.Input.Key.Down => 1, _ => 0 };
            if (step == 0 || segments.Count == 0) return;
            int next = (tabs.SelectedIndex + step + segments.Count) % segments.Count;
            tabs.SelectedIndex = next;
            segments[next].Focus(Avalonia.Input.NavigationMethod.Directional);
            e.Handled = true;
        };
        tabs.SelectionChanged += (_, _) => Sync();
        Sync();

        var track = new Border
        {
            Child = row, CornerRadius = new CornerRadius(7), Padding = new Thickness(2),
            Margin = new Thickness(8, 6, 8, 10), Resources = SegmentColours(),
        };
        track.Bind(Border.BackgroundProperty, track.GetResourceObservable("LbSegmentTrack"));
        Ui.Name(track, "Pages");
        Avalonia.Automation.AutomationProperties.SetControlTypeOverride(track, Avalonia.Automation.Peers.AutomationControlType.Tab);
        return track;
    }

    /// <summary>
    /// Toggle buttons in a toolbar (Settings panes, Cut me out, Look): no fill when off; a subtle
    /// fill and the accent colour when on, as in Mac toolbars, instead of Fluent's solid accent.
    /// </summary>
    public static ResourceDictionary ToolbarToggleColours()
    {
        var r = new ResourceDictionary();
        foreach (var (variant, dark) in new[] { (ThemeVariant.Light, false), (ThemeVariant.Dark, true) })
        {
            uint on = dark ? 0x26FFFFFFu : 0x14000000u, hover = dark ? 0x14FFFFFFu : 0x0C000000u;
            uint text = dark ? 0xFFE5E5EAu : 0xFF3A3A3Cu, accent = dark ? 0xFF4DA3FFu : 0xFF0A64DCu;
            var d = new ResourceDictionary();
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                d["ToggleButtonBackground" + state] = state == "" ? Brushes.Transparent : B(hover);
                d["ToggleButtonBackgroundChecked" + state] = B(on);
                d["ToggleButtonForeground" + state] = B(text);
                d["ToggleButtonForegroundChecked" + state] = B(accent);
                d["ToggleButtonBorderBrush" + state] = Brushes.Transparent;
                d["ToggleButtonBorderBrushChecked" + state] = Brushes.Transparent;
            }
            r.ThemeDictionaries[variant] = d;
        }
        return r;
    }

    private static ResourceDictionary SegmentColours()
    {
        var r = new ResourceDictionary();
        foreach (var (variant, dark) in new[] { (ThemeVariant.Light, false), (ThemeVariant.Dark, true) })
        {
            uint track = dark ? 0xFF2E2E31u : 0xFFE0E0E3u;
            uint hover = dark ? 0xFF3A3A3Du : 0xFFD6D6DAu;
            uint selected = dark ? 0xFF636366u : 0xFFFFFFFFu;
            uint text = dark ? 0xFFF2F2F7u : 0xFF1D1D1Fu;
            var d = new ResourceDictionary { ["LbSegmentTrack"] = B(track) };
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                d["ToggleButtonBackground" + state] = B(state == "" ? track : hover);
                d["ToggleButtonBackgroundChecked" + state] = B(selected);
                d["ToggleButtonForeground" + state] = B(text);
                d["ToggleButtonForegroundChecked" + state] = B(text);
                d["ToggleButtonBorderBrush" + state] = Brushes.Transparent;
                d["ToggleButtonBorderBrushChecked" + state] = Brushes.Transparent;
            }
            r.ThemeDictionaries[variant] = d;
        }
        return r;
    }
}
