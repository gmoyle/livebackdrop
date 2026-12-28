using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LiveBackdrop.Core.Config;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// One row of the main window's sidebar, as in Finder or Music: a small picture, a name, a line
/// under it, and something at the trailing edge (a shortcut, a badge). It is a radio button, so
/// arrow keys move between rows and VoiceOver reads which one is in use; the one in use is drawn in
/// the selection colour. Right-click (or Control-click) opens its menu.
/// </summary>
internal sealed class SidebarRow : RadioButton
{
    private readonly TextBlock _title, _subtitle;
    private readonly List<TextBlock> _trailing = new();

    public SidebarRow(string group, Control picture, string title, string? subtitle, params Control[] trailing)
    {
        GroupName = group;
        MinHeight = subtitle is null ? 28 : 40;
        Margin = new Thickness(8, 1);
        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Arrow);
        _title = new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 };
        _subtitle = new TextBlock { Text = subtitle, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11, IsVisible = subtitle is not null };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0), Children = { _title, _subtitle } };
        var trail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var t in trailing)
        {
            trail.Children.Add(t);
            if (t is TextBlock tb) _trailing.Add(tb);
        }
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        picture.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        Grid.SetColumn(trail, 2);
        grid.Children.Add(picture);
        grid.Children.Add(text);
        grid.Children.Add(trail);
        Content = grid;
        Template = new FuncControlTemplate<SidebarRow>((row, _) => new ContentPresenter
        {
            Name = "PART_ContentPresenter",
            [!ContentPresenter.ContentProperty] = row[!ContentProperty],
            [!ContentPresenter.BackgroundProperty] = row[!BackgroundProperty],
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 4),
        });
        FocusAdorner = new FuncTemplate<Control>(() =>
        {
            var ring = new Border { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6) };
            ring.Bind(Border.BorderBrushProperty, ring.GetResourceObservable("LbAccent"));
            return ring;
        });
        IsCheckedChanged += (_, _) => Restyle();
        PointerEntered += (_, _) => Restyle();
        PointerExited += (_, _) => Restyle();
        ActualThemeVariantChanged += (_, _) => Restyle();
        AttachedToVisualTree += (_, _) => Restyle();
    }

    private void Restyle()
    {
        bool on = IsChecked == true;
        Background = on ? Brush("LbSelection") : IsPointerOver ? Brush("LbRowHover") : Brushes.Transparent;
        var text = on ? Brushes.White : null;
        var secondary = on ? new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) : Brush("LbSecondaryText");
        if (text is null) _title.ClearValue(TextBlock.ForegroundProperty); else _title.Foreground = text;
        _subtitle.Foreground = secondary;
        foreach (var t in _trailing) t.Foreground = secondary;
        foreach (var icon in this.GetLogicalDescendants().OfType<SymbolIcon>())
            if (on) icon.Foreground = Brushes.White; else icon.ClearValue(SymbolIcon.ForegroundProperty);
    }

    private IBrush? Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;

    /// <summary>The picture at the start of a row: a symbol in a small rounded tile, or a thumbnail.</summary>
    public static Control Tile(string symbol, Bitmap? thumbnail = null, double width = 36, double height = 24)
    {
        var tile = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(5), ClipToBounds = true };
        if (thumbnail is not null)
            tile.Child = new Image { Source = thumbnail, Stretch = Stretch.UniformToFill };
        else
        {
            tile.Bind(Border.BackgroundProperty, tile.GetResourceObservable("LbRowHover"));
            tile.Child = new SymbolIcon(symbol, 13) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        return tile;
    }

    /// <summary>A small capsule label at a row's trailing edge ("Backup", "New").</summary>
    public static Control Badge(string text)
    {
        var label = new TextBlock { Text = text.ToUpperInvariant(), FontSize = 9, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White };
        var badge = new Border { Padding = new Thickness(5, 1), CornerRadius = new CornerRadius(4), Child = label, VerticalAlignment = VerticalAlignment.Center };
        badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("LbAccent"));
        return badge;
    }

    /// <summary>The SF Symbol for a kind of source.</summary>
    public static string SymbolFor(CameraDefinition? c) => c?.Kind switch
    {
        null => "circle.lefthalf.filled",
        CameraKind.MacCamera or CameraKind.LocalDevice or CameraKind.WindowsCamera => "web.camera",
        CameraKind.Wyze => "video",
        CameraKind.Rtsp when string.Equals(c.Origin, "ONVIF", StringComparison.OrdinalIgnoreCase) => "video",
        CameraKind.Rtsp or CameraKind.Http => "link",
        CameraKind.File => Sources.IsPicture(c.Address) ? "photo" : "film",
        _ => "video",
    };

    private static readonly Dictionary<string, (DateTime, Bitmap?)> Thumbs = new();

    /// <summary>A small thumbnail of a picture background, decoded once per change of the file; null for anything else.</summary>
    public static Bitmap? Thumbnail(CameraDefinition? c)
    {
        if (c is not { Kind: CameraKind.File } || !Sources.IsPicture(c.Address) || !File.Exists(c.Address)) return null;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(c.Address);
            if (Thumbs.TryGetValue(c.Address, out var hit) && hit.Item1 == stamp) return hit.Item2;
            using var f = File.OpenRead(c.Address);
            var bmp = Bitmap.DecodeToWidth(f, 96);
            Thumbs[c.Address] = (stamp, bmp);
            return bmp;
        }
        catch (Exception) { return null; } // unreadable, or a format Avalonia can't decode (HEIC): the symbol stands in
    }
}
