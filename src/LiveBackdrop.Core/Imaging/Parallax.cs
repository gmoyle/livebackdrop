namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Makes the background behave like a view through a window: when you move
/// your head, the scene shifts slightly the other way, which reads as depth.
/// The head is found in the cut-out mask (the top of the person). Where you
/// normally sit is learned slowly, so the scene is centred on your usual
/// spot and only moves when you do. The background is zoomed in a little to
/// leave room to move without showing an edge.
/// </summary>
public sealed class Parallax
{
    private float _restX = float.NaN, _restY;
    private float _offX, _offY;

    /// <summary>Zoom at full strength (a fraction of the frame), which is also the room to move.</summary>
    public const float MaxZoom = 0.12f;

    /// <summary>Current crop of the background, in fractions of its size: (x, y, width, height).</summary>
    public (float X, float Y, float W, float H) Crop { get; private set; } = (0, 0, 1, 1);

    public void Reset()
    {
        _restX = float.NaN;
        _offX = _offY = 0;
        Crop = (0, 0, 1, 1);
    }

    /// <summary>Head position (fractions of the frame) from the mask, or null if nobody is there.</summary>
    public static (float X, float Y)? FindHead(AlphaMask mask)
    {
        int w = mask.Width, h = mask.Height, step = Math.Max(1, w / 160);
        var d = mask.Data;
        int top = -1;
        for (int y = 0; y < h && top < 0; y += step)
            for (int x = 0; x < w; x += step)
                if (d[y * w + x] >= 160) { top = y; break; }
        if (top < 0) return null;
        // The head: the person's pixels in a band below the top.
        int band = Math.Max(step, h / 8);
        long sx = 0; int n = 0;
        for (int y = top; y < Math.Min(h, top + band); y += step)
            for (int x = 0; x < w; x += step)
                if (d[y * w + x] >= 160) { sx += x; n++; }
        if (n < 3) return null;
        return (sx / (float)n / w, (top + band / 2f) / h);
    }

    /// <param name="strength">0..100.</param>
    /// <returns>True if the crop changed enough to redraw the background.</returns>
    public bool Update(AlphaMask mask, int strength)
    {
        float s = Math.Clamp(strength, 0, 100) / 100f;
        float zoom = MaxZoom * s;
        var head = s > 0 ? FindHead(mask) : null;
        float tx = 0, ty = 0;
        if (head is { } hp)
        {
            if (float.IsNaN(_restX)) { _restX = hp.X; _restY = hp.Y; }
            // Your usual spot drifts towards where you are over ~20 s.
            _restX += (hp.X - _restX) * 0.005f;
            _restY += (hp.Y - _restY) * 0.005f;
            // Move the scene against your head, at most the room the zoom leaves.
            tx = Math.Clamp(-(hp.X - _restX) * 0.6f * s, -zoom / 2, zoom / 2);
            ty = Math.Clamp(-(hp.Y - _restY) * 0.4f * s, -zoom / 2, zoom / 2);
        }
        _offX += (tx - _offX) * 0.25f;
        _offY += (ty - _offY) * 0.25f;

        float cw = 1 / (1 + zoom), ch = cw;
        float cx = Math.Clamp((1 - cw) / 2 - _offX * cw, 0, 1 - cw);
        float cy = Math.Clamp((1 - ch) / 2 - _offY * ch, 0, 1 - ch);
        var next = (cx, cy, cw, ch);
        // Ignore sub-pixel-ish changes (1/2000 of the frame) so a still head costs nothing.
        var c = Crop;
        bool changed = Math.Abs(c.X - cx) > 0.0005f || Math.Abs(c.Y - cy) > 0.0005f || Math.Abs(c.W - cw) > 0.0005f;
        if (changed) Crop = next;
        return changed;
    }

    /// <summary>Bilinear copy of the crop of <paramref name="src"/> into all of <paramref name="dst"/> (same size).</summary>
    public static void Render(Frame src, (float X, float Y, float W, float H) crop, Frame dst)
    {
        if (crop.W >= 0.9999f && crop.H >= 0.9999f) { src.CopyTo(dst); return; }
        int sw = src.Width, sh = src.Height, dw = dst.Width, dh = dst.Height;
        var s = src.Data; var d = dst.Data;
        float x0 = crop.X * sw, y0 = crop.Y * sh, kx = crop.W * sw / dw, ky = crop.H * sh / dh;
        Parallel.For(0, dh, y =>
        {
            float fy = Math.Clamp(y0 + (y + 0.5f) * ky - 0.5f, 0, sh - 1);
            int ya = (int)fy, yb = Math.Min(ya + 1, sh - 1);
            float wy = fy - ya;
            int o = y * dw * 4;
            for (int x = 0; x < dw; x++, o += 4)
            {
                float fx = Math.Clamp(x0 + (x + 0.5f) * kx - 0.5f, 0, sw - 1);
                int xa = (int)fx, xb = Math.Min(xa + 1, sw - 1);
                float wx = fx - xa;
                int a = (ya * sw + xa) * 4, b = (ya * sw + xb) * 4, c = (yb * sw + xa) * 4, e = (yb * sw + xb) * 4;
                for (int ch = 0; ch < 3; ch++)
                {
                    float top = s[a + ch] + (s[b + ch] - s[a + ch]) * wx;
                    float bot = s[c + ch] + (s[e + ch] - s[c + ch]) * wx;
                    d[o + ch] = (byte)(top + (bot - top) * wy + 0.5f);
                }
                d[o + 3] = 255;
            }
        });
    }
}
