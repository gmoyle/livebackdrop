namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Scales a BGRA image to cover a frame (scale up or down to fill, then
/// centre-crop), the same framing ffmpeg sources get. Bilinear, fixed-point.
/// </summary>
public static class FrameScaler
{
    public static void CoverInto(ReadOnlySpan<byte> src, int srcWidth, int srcHeight, int srcStride, Frame dst, bool mirror = false)
    {
        if (srcWidth <= 0 || srcHeight <= 0) throw new ArgumentOutOfRangeException(nameof(srcWidth));
        if (srcStride < srcWidth * 4 || src.Length < srcStride * (srcHeight - 1) + srcWidth * 4)
            throw new ArgumentException("Source buffer is smaller than its dimensions.", nameof(src));

        // Region of the source that maps onto the whole destination.
        double scale = Math.Max((double)dst.Width / srcWidth, (double)dst.Height / srcHeight);
        double cropW = dst.Width / scale, cropH = dst.Height / scale;
        double x0 = (srcWidth - cropW) / 2, y0 = (srcHeight - cropH) / 2;
        double step = 1 / scale;

        // Per-column source positions in 16.16 fixed point (pixel centres).
        var xs = new int[dst.Width];
        var xf = new int[dst.Width];
        for (int x = 0; x < dst.Width; x++)
        {
            int dx = mirror ? dst.Width - 1 - x : x;
            double sx = Math.Clamp(x0 + (dx + 0.5) * step - 0.5, 0, srcWidth - 1);
            int ix = Math.Min((int)sx, srcWidth - 2 < 0 ? 0 : srcWidth - 2);
            xs[x] = ix;
            xf[x] = srcWidth == 1 ? 0 : (int)((sx - ix) * 256);
        }

        var d = dst.Data.AsSpan();
        for (int y = 0; y < dst.Height; y++)
        {
            double sy = Math.Clamp(y0 + (y + 0.5) * step - 0.5, 0, srcHeight - 1);
            int iy = Math.Min((int)sy, Math.Max(0, srcHeight - 2));
            int fy = srcHeight == 1 ? 0 : (int)((sy - iy) * 256);
            var row0 = src.Slice(iy * srcStride);
            var row1 = srcHeight == 1 ? row0 : src.Slice((iy + 1) * srcStride);
            int o = y * dst.Stride;
            for (int x = 0; x < dst.Width; x++, o += 4)
            {
                int i0 = xs[x] * 4, i1 = srcWidth == 1 ? i0 : i0 + 4, fx = xf[x];
                for (int c = 0; c < 3; c++)
                {
                    int top = row0[i0 + c] * (256 - fx) + row0[i1 + c] * fx;
                    int bot = row1[i0 + c] * (256 - fx) + row1[i1 + c] * fx;
                    d[o + c] = (byte)((top * (256 - fy) + bot * fy + 32768) >> 16);
                }
                d[o + 3] = 255;
            }
        }
    }
}
