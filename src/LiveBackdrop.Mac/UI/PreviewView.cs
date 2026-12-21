using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// Shows frames from the render thread: each is copied once into a spare
/// buffer, and the UI thread puts the newest on screen (older ones are skipped).
/// </summary>
internal sealed class PreviewView : Control
{
    private readonly object _gate = new();
    private byte[] _pending = Array.Empty<byte>();
    private int _pw, _ph;
    private bool _fresh, _posted;
    private long _lastTick;
    private WriteableBitmap? _bitmap;
    private string? _overlay, _bigText;

    public int MaxFps { get; set; } = 24;

    /// <summary>A line along the bottom (e.g. "reconnecting").</summary>
    public string? Overlay { get => _overlay; set { _overlay = value; InvalidateVisual(); } }

    /// <summary>Large text in the middle, shown when there's no picture (or over it).</summary>
    public string? BigText { get => _bigText; set { _bigText = value; InvalidateVisual(); } }

    /// <summary>While true, live frames are ignored (a captured still stays on screen).</summary>
    public bool Frozen { get; set; }

    /// <summary>Shows one picture and freezes on it.</summary>
    public void ShowStill(Frame frame)
    {
        Frozen = true;
        Push(frame);
    }

    /// <summary>Any thread.</summary>
    public void Submit(Frame frame)
    {
        if (Frozen) return;
        long now = Environment.TickCount64;
        if (now - _lastTick < 1000 / Math.Max(1, MaxFps)) return;
        _lastTick = now;
        Push(frame);
    }

    private void Push(Frame frame)
    {
        lock (_gate)
        {
            int n = frame.Width * frame.Height * 4;
            if (_pending.Length != n) _pending = new byte[n];
            Buffer.BlockCopy(frame.Data, 0, _pending, 0, n);
            _pw = frame.Width;
            _ph = frame.Height;
            _fresh = true;
            if (_posted) return;
            _posted = true;
        }
        Dispatcher.UIThread.Post(Flush, DispatcherPriority.Render);
    }

    public void Clear()
    {
        lock (_gate) { _fresh = false; }
        _bitmap?.Dispose();
        _bitmap = null;
        InvalidateVisual();
    }

    private unsafe void Flush()
    {
        lock (_gate)
        {
            _posted = false;
            if (!_fresh) return;
            _fresh = false;
            if (_bitmap is null || _bitmap.PixelSize.Width != _pw || _bitmap.PixelSize.Height != _ph)
            {
                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(new PixelSize(_pw, _ph), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using var fb = _bitmap.Lock();
            fixed (byte* src = _pending)
            {
                int row = _pw * 4;
                for (int y = 0; y < _ph; y++)
                    Buffer.MemoryCopy(src + y * row, (byte*)fb.Address + y * fb.RowBytes, fb.RowBytes, row);
            }
        }
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(24, 26, 30)), area);
        if (_bitmap is { } bmp)
        {
            double scale = Math.Min(area.Width / bmp.PixelSize.Width, area.Height / bmp.PixelSize.Height);
            var size = new Size(bmp.PixelSize.Width * scale, bmp.PixelSize.Height * scale);
            var dest = new Rect(new Point((area.Width - size.Width) / 2, (area.Height - size.Height) / 2), size);
            context.DrawImage(bmp, new Rect(0, 0, bmp.PixelSize.Width, bmp.PixelSize.Height), dest);
        }
        if (!string.IsNullOrEmpty(_bigText)) DrawCentered(context, area, _bigText, 20, area.Height / 2);
        if (!string.IsNullOrEmpty(_overlay)) DrawCentered(context, area, _overlay, 13, area.Height - 28);
    }

    private static void DrawCentered(DrawingContext context, Rect area, string text, double size, double centreY)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, size, Brushes.White)
        {
            MaxTextWidth = Math.Max(50, area.Width - 40),
        };
        var origin = new Point((area.Width - ft.Width) / 2, centreY - ft.Height / 2);
        context.FillRectangle(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), new Rect(origin.X - 10, origin.Y - 6, ft.Width + 20, ft.Height + 12), 6);
        context.DrawText(ft, origin);
    }
}
