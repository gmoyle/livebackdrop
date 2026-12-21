using System.Drawing.Imaging;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.App.UI;

/// <summary>
/// Shows the composited output. The render thread hands frames over via
/// <see cref="Submit"/> (cheap copy, throttled); painting happens on the UI thread.
/// </summary>
public sealed class PreviewControl : Control
{
    private readonly object _gate = new();
    private byte[]? _pending;
    private int _pw, _ph;
    private bool _invalidateQueued;
    private long _lastSubmit;
    private Bitmap? _bitmap;

    public string? Overlay { get; set; }

    /// <summary>Large centred text over the picture (e.g. a countdown). Null hides it.</summary>
    public string? BigText
    {
        get => _bigText;
        set { _bigText = value; if (IsHandleCreated) Invalidate(); }
    }
    private string? _bigText;

    /// <summary>While set, live frames are ignored and the still from <see cref="ShowStill"/> stays up.</summary>
    public bool Frozen { get; set; }
    public int MaxFps { get; set; } = 24;

    public PreviewControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Black;
    }

    /// <summary>Called from the render thread.</summary>
    public void Submit(Frame frame)
    {
        long now = Environment.TickCount64;
        if (Frozen || now - _lastSubmit < 1000 / MaxFps || !IsHandleCreated) return;
        _lastSubmit = now;
        lock (_gate)
        {
            if (_pending is null || _pending.Length != frame.ByteLength) _pending = new byte[frame.ByteLength];
            Buffer.BlockCopy(frame.Data, 0, _pending, 0, frame.ByteLength);
            _pw = frame.Width; _ph = frame.Height;
            if (_invalidateQueued) return;
            _invalidateQueued = true;
        }
        try { BeginInvoke(Invalidate); } catch (InvalidOperationException) { }
    }

    /// <summary>Shows one picture and freezes the preview on it.</summary>
    public void ShowStill(Frame frame)
    {
        Frozen = true;
        lock (_gate)
        {
            _pending = (byte[])frame.Data.Clone();
            _pw = frame.Width; _ph = frame.Height;
        }
        if (IsHandleCreated) Invalidate();
    }

    public void Clear()
    {
        lock (_gate) _pending = null;
        _bitmap?.Dispose();
        _bitmap = null;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        lock (_gate)
        {
            _invalidateQueued = false;
            if (_pending is not null)
            {
                if (_bitmap is null || _bitmap.Width != _pw || _bitmap.Height != _ph)
                {
                    _bitmap?.Dispose();
                    _bitmap = new Bitmap(_pw, _ph, PixelFormat.Format32bppRgb);
                }
                var data = _bitmap.LockBits(new Rectangle(0, 0, _pw, _ph), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < _ph; y++)
                        System.Runtime.InteropServices.Marshal.Copy(_pending, y * _pw * 4, data.Scan0 + y * data.Stride, _pw * 4);
                }
                finally { _bitmap.UnlockBits(data); }
            }
        }

        var g = e.Graphics;
        g.Clear(BackColor);
        if (_bitmap is not null)
        {
            // Letterbox to keep the aspect ratio.
            float scale = Math.Min(Width / (float)_bitmap.Width, Height / (float)_bitmap.Height);
            int w = (int)(_bitmap.Width * scale), h = (int)(_bitmap.Height * scale);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(_bitmap, (Width - w) / 2, (Height - h) / 2, w, h);
        }

        if (!string.IsNullOrEmpty(_bigText))
        {
            // Wrapped to the control, and smaller until it fits (short countdown digits stay big).
            int maxWidth = Math.Max(40, Width - 48);
            float px = Math.Max(12f, Height / 5f);
            Font big;
            SizeF size;
            while (true)
            {
                big = new Font(Font.FontFamily, px, FontStyle.Bold, GraphicsUnit.Pixel);
                size = g.MeasureString(_bigText, big, maxWidth);
                if (size.Height <= Height * 0.6f || px <= 12f) break;
                big.Dispose();
                px = Math.Max(12f, px * 0.8f);
            }
            using (big)
            {
                float x = (Width - size.Width) / 2, y = (Height - size.Height) / 2;
                using var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0));
                g.FillRectangle(shade, x - 16, y - 8, size.Width + 32, size.Height + 16);
                using var center = new StringFormat { Alignment = StringAlignment.Center };
                g.DrawString(_bigText, big, Brushes.White, new RectangleF(x, y, size.Width + 1, size.Height + 1), center);
            }
        }

        if (!string.IsNullOrEmpty(Overlay))
        {
            using var f = new Font(Font.FontFamily, 10f);
            var size = g.MeasureString(Overlay, f);
            using var bg = new SolidBrush(Color.FromArgb(160, 0, 0, 0));
            g.FillRectangle(bg, 8, Height - size.Height - 16, size.Width + 12, size.Height + 8);
            g.DrawString(Overlay, f, Brushes.White, 14, Height - size.Height - 12);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _bitmap?.Dispose();
        base.Dispose(disposing);
    }
}
