using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// An SF Symbol, drawn by macOS as a template and painted here in the current text colour (or
/// <see cref="Foreground"/>), so it follows Light and Dark and the selection colour. Off a Mac, or
/// for a name macOS doesn't know, it keeps its size and draws nothing.
/// </summary>
internal sealed class SymbolIcon : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<SymbolIcon>();

    private static readonly Dictionary<(string, double, int), Bitmap?> Cache = new();
    private readonly Bitmap? _mask;
    private readonly double _size;

    public SymbolIcon(string name, double size = 15, int weight = 3)
    {
        _size = size;
        _mask = Load(name, size, weight);
        Ui.Name(this, "");
        IsHitTestVisible = false;
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    static SymbolIcon() => AffectsRender<SymbolIcon>(ForegroundProperty);

    private static unsafe Bitmap? Load(string name, double size, int weight)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue((name, size, weight), out var cached)) return cached;
            Bitmap? bmp = null;
            try
            {
                if (MacNative.Available)
                {
                    int n = MacNative.lb_symbol_png(name, size, weight, 2, null, 0);
                    if (n > 0)
                    {
                        var bytes = new byte[n];
                        fixed (byte* p = bytes) MacNative.lb_symbol_png(name, size, weight, 2, p, n);
                        bmp = new Bitmap(new MemoryStream(bytes));
                    }
                }
            }
            catch (EntryPointNotFoundException) { } // an older native layer: no icons
            Cache[(name, size, weight)] = bmp;
            return bmp;
        }
    }

    protected override Size MeasureOverride(Size availableSize) =>
        _mask is { } m ? new Size(m.Size.Width / 2, m.Size.Height / 2) : new Size(_size, _size);

    public override void Render(DrawingContext context)
    {
        if (_mask is null) return;
        var rect = new Rect(Bounds.Size);
        var brush = Foreground ?? Brushes.Gray;
        using (context.PushOpacityMask(new ImageBrush(_mask) { Stretch = Stretch.Uniform }, rect))
            context.FillRectangle(brush, rect);
    }
}
