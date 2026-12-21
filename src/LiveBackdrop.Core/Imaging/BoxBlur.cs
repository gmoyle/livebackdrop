namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Fast approximate Gaussian blur: three passes of a separable sliding-window
/// box blur. Each pass is O(pixels) regardless of radius.
/// </summary>
public static class BoxBlur
{
    /// <summary>Blurs a BGRA frame in place. <paramref name="scratch"/> must be the same size.</summary>
    public static void Apply(Frame frame, Frame scratch, int radius, int passes = 3)
    {
        if (radius <= 0) return;
        if (!frame.SameSizeAs(scratch)) throw new ArgumentException("Scratch frame must match.", nameof(scratch));
        for (int p = 0; p < passes; p++)
        {
            Horizontal(frame.Data, scratch.Data, frame.Width, frame.Height, 4, radius);
            Vertical(scratch.Data, frame.Data, frame.Width, frame.Height, 4, radius);
        }
    }

    /// <summary>Blurs a single-channel mask in place.</summary>
    public static void Apply(AlphaMask mask, byte[] scratch, int radius, int passes = 2)
    {
        if (radius <= 0) return;
        if (scratch.Length < mask.Data.Length) throw new ArgumentException("Scratch too small.", nameof(scratch));
        for (int p = 0; p < passes; p++)
        {
            Horizontal(mask.Data, scratch, mask.Width, mask.Height, 1, radius);
            Vertical(scratch, mask.Data, mask.Width, mask.Height, 1, radius);
        }
    }

    // Edge pixels are clamped (repeated), so a constant image stays constant and
    // there is no dark halo creeping in from the border.
    private static void Horizontal(byte[] src, byte[] dst, int w, int h, int ch, int r)
    {
        int window = 2 * r + 1;
        Parallel.For(0, h, y =>
        {
            int row = y * w * ch;
            Span<int> sum = stackalloc int[4];
            for (int c = 0; c < ch; c++)
            {
                int s = 0;
                for (int k = -r; k <= r; k++) s += src[row + Math.Clamp(k, 0, w - 1) * ch + c];
                sum[c] = s;
            }
            for (int x = 0; x < w; x++)
            {
                int outIdx = row + x * ch;
                int addX = Math.Min(x + r + 1, w - 1) * ch;
                int subX = Math.Max(x - r, 0) * ch;
                for (int c = 0; c < ch; c++)
                {
                    dst[outIdx + c] = (byte)((sum[c] + r) / window);
                    sum[c] += src[row + addX + c] - src[row + subX + c];
                }
            }
        });
    }

    private static void Vertical(byte[] src, byte[] dst, int w, int h, int ch, int r)
    {
        int window = 2 * r + 1;
        int stride = w * ch;
        Parallel.For(0, w, x =>
        {
            int col = x * ch;
            Span<int> sum = stackalloc int[4];
            for (int c = 0; c < ch; c++)
            {
                int s = 0;
                for (int k = -r; k <= r; k++) s += src[Math.Clamp(k, 0, h - 1) * stride + col + c];
                sum[c] = s;
            }
            for (int y = 0; y < h; y++)
            {
                int outIdx = y * stride + col;
                int addY = Math.Min(y + r + 1, h - 1) * stride;
                int subY = Math.Max(y - r, 0) * stride;
                for (int c = 0; c < ch; c++)
                {
                    dst[outIdx + c] = (byte)((sum[c] + r) / window);
                    sum[c] += src[addY + col + c] - src[subY + col + c];
                }
            }
        });
    }
}
