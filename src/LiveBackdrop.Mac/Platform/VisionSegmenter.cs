using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.Platform;

/// <summary>
/// Finds you with macOS's own person segmentation (Vision), which runs on the
/// Neural Engine and needs no download. Its cut-out is scaled up along the
/// picture's own edges with the same guided filter the downloaded model uses.
/// </summary>
public sealed unsafe class VisionSegmenter : ISegmenter
{
    private readonly object _gate = new();
    private readonly int _quality;
    private readonly int _smallWidth;
    private IntPtr _handle;
    private AlphaMask? _small;
    private float[] _rgb = Array.Empty<float>();
    private readonly GuidedUpsampler _upsampler = new();

    public string Description { get; }

    /// <param name="quality">0 fast, 1 balanced, 2 accurate.</param>
    /// <param name="width">The width the cut-out is worked out at before it's sharpened.</param>
    public VisionSegmenter(int quality, int width, double aspect, ILogger log)
    {
        if (!MacNative.Available) throw new InvalidOperationException("macOS's person finder isn't available here.");
        _quality = Math.Clamp(quality, 0, 2);
        _smallWidth = Math.Max(64, width);
        _handle = MacNative.lb_segmenter_create(_quality);
        if (_handle == IntPtr.Zero) throw new InvalidOperationException("macOS's person finder wouldn't start: " + MacNative.LastError);
        Description = "macOS Vision (" + (_quality switch { 0 => "fast", 1 => "balanced", _ => "accurate" }) + ")";
        log.Info("Background removal: " + Description);
    }

    public void Segment(Frame frame, AlphaMask mask)
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(VisionSegmenter));
            // Work at a small size in the frame's shape (crops from FocusedSegmenter can be any shape).
            int w = Math.Min(_smallWidth, frame.Width) & ~1;
            int h = Math.Max(2, (int)Math.Round(w * frame.Height / (double)frame.Width)) & ~1;
            if (_small is null || _small.Width != w || _small.Height != h) _small = new AlphaMask(w, h);

            int r;
            fixed (byte* src = frame.Data) fixed (byte* dst = _small.Data)
                r = MacNative.lb_segmenter_run(_handle, src, frame.Width, frame.Height, frame.Stride, dst, w, h);
            if (r < 0) throw new InvalidOperationException("Person finding failed: " + MacNative.LastError);

            if (mask.Width == frame.Width && mask.Height == frame.Height && mask.Width > w)
            {
                FillRgb(frame, w, h);
                _upsampler.Upsample(_rgb.AsMemory(0, 3 * w * h), _small, frame, mask);
            }
            else AlphaMask.Resize(_small, mask);
        }
    }

    /// <summary>The frame at the small size as planar RGB 0..1, the guide for scaling up.</summary>
    private void FillRgb(Frame frame, int w, int h)
    {
        int plane = w * h;
        if (_rgb.Length < plane * 3) _rgb = new float[plane * 3];
        var s = frame.Data;
        int fw = frame.Width, fh = frame.Height;
        float kx = fw / (float)w, ky = fh / (float)h;
        const float inv = 1f / 255f;
        for (int y = 0; y < h; y++)
        {
            int srow = Math.Min(fh - 1, (int)((y + 0.5f) * ky)) * fw * 4;
            for (int x = 0; x < w; x++)
            {
                int si = srow + Math.Min(fw - 1, (int)((x + 0.5f) * kx)) * 4;
                int di = y * w + x;
                _rgb[di] = s[si + 2] * inv;
                _rgb[plane + di] = s[si + 1] * inv;
                _rgb[2 * plane + di] = s[si] * inv;
            }
        }
    }

    // Vision keeps its own state between frames; there's nothing to reset short of a new handler.
    public void Reset()
    {
        lock (_gate)
        {
            if (_handle == IntPtr.Zero) return;
            MacNative.lb_segmenter_close(_handle);
            _handle = MacNative.lb_segmenter_create(_quality);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_handle != IntPtr.Zero) MacNative.lb_segmenter_close(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
