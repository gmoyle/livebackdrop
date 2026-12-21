namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Blends the foreground person over the background using a coverage mask, and
/// prepares the background (blur, colour correction) beforehand.
/// </summary>
public sealed class Compositor
{
    private readonly ColorCorrector _bgColor = new();
    private readonly ColorCorrector _fgColor = new();
    private Frame? _small, _smallScratch;

    /// <summary>
    /// Maximum blur radius (in output pixels at 720p-equivalent) reached at 100%.
    /// </summary>
    public const int MaxBlurRadius = 48;

    /// <summary>Scales a 0-100 blur setting to a radius for the given frame height.</summary>
    public static int BlurRadiusFor(int blurPercent, int frameHeight)
    {
        if (blurPercent <= 0) return 0;
        double scale = frameHeight / 720.0;
        return Math.Max(1, (int)Math.Round(Math.Clamp(blurPercent, 0, 100) / 100.0 * MaxBlurRadius * scale));
    }

    /// <summary>
    /// Blurs and colour-corrects <paramref name="background"/> in place.
    /// Large radii are run on a quarter-resolution copy and upsampled: it looks
    /// identical for a blur and is ~16x cheaper.
    /// </summary>
    public void PrepareBackground(Frame background, int blurPercent, ColorAdjustment color)
    {
        int radius = BlurRadiusFor(blurPercent, background.Height);
        if (radius > 0)
        {
            const int factor = 4;
            int sw = Math.Max(1, background.Width / factor), sh = Math.Max(1, background.Height / factor);
            if (_small is null || _small.Width != sw || _small.Height != sh)
            {
                _small = new Frame(sw, sh);
                _smallScratch = new Frame(sw, sh);
            }
            Downsample(background, _small);
            BoxBlur.Apply(_small, _smallScratch!, Math.Max(1, radius / factor));
            Upsample(_small, background);
        }
        _bgColor.Apply(background, color);
    }

    public void PrepareForeground(Frame foreground, ColorAdjustment color) => _fgColor.Apply(foreground, color);

    /// <summary>
    /// output = fg * a + bg * (1 - a), per channel, with a from <paramref name="mask"/>.
    /// The mask must already be at frame resolution.
    /// </summary>
    public static void Blend(Frame foreground, Frame background, AlphaMask mask, Frame output) =>
        Blend(foreground, background, mask, output, ChannelGains.One);

    /// <summary>As above, with the person's colour scaled by <paramref name="gains"/> (see <see cref="Relighter"/>).</summary>
    public static void Blend(Frame foreground, Frame background, AlphaMask mask, Frame output, ChannelGains gains)
    {
        if (!foreground.SameSizeAs(background) || !foreground.SameSizeAs(output))
            throw new ArgumentException("Foreground, background and output must be the same size.");
        if (mask.Width != foreground.Width || mask.Height != foreground.Height)
            throw new ArgumentException("Mask must match the frame size.", nameof(mask));

        var f = foreground.Data; var b = background.Data; var o = output.Data; var m = mask.Data;
        int w = foreground.Width;
        if (!gains.IsOne)
        {
            BlendWithGains(f, b, o, m, w, foreground.Height, gains);
            output.TimestampMs = foreground.TimestampMs;
            return;
        }

        Parallel.For(0, foreground.Height, y =>
        {
            int mi = y * w, pi = mi * 4, end = mi + w;
            for (; mi < end; mi++, pi += 4)
            {
                int a = m[mi];
                if (a == 255) { o[pi] = f[pi]; o[pi + 1] = f[pi + 1]; o[pi + 2] = f[pi + 2]; }
                else if (a == 0) { o[pi] = b[pi]; o[pi + 1] = b[pi + 1]; o[pi + 2] = b[pi + 2]; }
                else
                {
                    int ia = 255 - a;
                    o[pi] = (byte)((f[pi] * a + b[pi] * ia + 127) / 255);
                    o[pi + 1] = (byte)((f[pi + 1] * a + b[pi + 1] * ia + 127) / 255);
                    o[pi + 2] = (byte)((f[pi + 2] * a + b[pi + 2] * ia + 127) / 255);
                }
                o[pi + 3] = 255;
            }
        });
        output.TimestampMs = foreground.TimestampMs;
    }

    private static void BlendWithGains(byte[] f, byte[] b, byte[] o, byte[] m, int w, int h, ChannelGains gains)
    {
        var lb = new byte[256]; var lg = new byte[256]; var lr = new byte[256];
        Relighter.Tables(gains, lb, lg, lr);
        Parallel.For(0, h, y =>
        {
            int mi = y * w, pi = mi * 4, end = mi + w;
            for (; mi < end; mi++, pi += 4)
            {
                int a = m[mi], ia = 255 - a;
                o[pi] = (byte)((lb[f[pi]] * a + b[pi] * ia + 127) / 255);
                o[pi + 1] = (byte)((lg[f[pi + 1]] * a + b[pi + 1] * ia + 127) / 255);
                o[pi + 2] = (byte)((lr[f[pi + 2]] * a + b[pi + 2] * ia + 127) / 255);
                o[pi + 3] = 255;
            }
        });
    }

    /// <summary>Draws a BGRA overlay (with alpha, same size) over <paramref name="target"/>.</summary>
    public static void Overlay(Frame overlay, Frame target)
    {
        if (!overlay.SameSizeAs(target)) throw new ArgumentException("Overlay must match the frame size.");
        var s = overlay.Data; var d = target.Data;
        int stride = target.Stride;
        Parallel.For(0, target.Height, y =>
        {
            int end = (y + 1) * stride;
            for (int i = y * stride; i < end; i += 4)
            {
                int a = s[i + 3];
                if (a == 0) continue;
                int ia = 255 - a;
                d[i] = (byte)((s[i] * a + d[i] * ia + 127) / 255);
                d[i + 1] = (byte)((s[i + 1] * a + d[i + 1] * ia + 127) / 255);
                d[i + 2] = (byte)((s[i + 2] * a + d[i + 2] * ia + 127) / 255);
            }
        });
    }

    /// <summary>Mirrors a frame horizontally in place.</summary>
    public static void MirrorHorizontally(Frame frame)
    {
        var d = frame.Data;
        int w = frame.Width, stride = frame.Stride;
        Parallel.For(0, frame.Height, y =>
        {
            var row = d.AsSpan(y * stride, stride);
            var px = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, int>(row);
            px.Reverse();
        });
    }

    // Box-average downsample by an integer-ish factor.
    private static void Downsample(Frame src, Frame dst)
    {
        int fx = src.Width / dst.Width, fy = src.Height / dst.Height;
        int n = fx * fy;
        var s = src.Data; var d = dst.Data;
        int sStride = src.Stride, dw = dst.Width;
        Parallel.For(0, dst.Height, y =>
        {
            for (int x = 0; x < dw; x++)
            {
                int sb = 0, sg = 0, sr = 0;
                for (int j = 0; j < fy; j++)
                {
                    int row = (y * fy + j) * sStride + x * fx * 4;
                    for (int i = 0; i < fx; i++)
                    {
                        int p = row + i * 4;
                        sb += s[p]; sg += s[p + 1]; sr += s[p + 2];
                    }
                }
                int o = (y * dw + x) * 4;
                d[o] = (byte)(sb / n); d[o + 1] = (byte)(sg / n); d[o + 2] = (byte)(sr / n); d[o + 3] = 255;
            }
        });
    }

    private static void Upsample(Frame src, Frame dst)
    {
        int sw = src.Width, sh = src.Height, dw = dst.Width;
        var s = src.Data; var d = dst.Data;
        float kx = sw / (float)dst.Width, ky = sh / (float)dst.Height;
        Parallel.For(0, dst.Height, y =>
        {
            float fy = Math.Clamp((y + 0.5f) * ky - 0.5f, 0, sh - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, sh - 1);
            float wy = fy - y0;
            for (int x = 0; x < dw; x++)
            {
                float fx = Math.Clamp((x + 0.5f) * kx - 0.5f, 0, sw - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, sw - 1);
                float wx = fx - x0;
                int a = (y0 * sw + x0) * 4, b = (y0 * sw + x1) * 4, c = (y1 * sw + x0) * 4, e = (y1 * sw + x1) * 4;
                int o = (y * dw + x) * 4;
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
