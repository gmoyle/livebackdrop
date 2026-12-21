namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// BGRA → NV12 (BT.601 limited range), the format virtual-camera drivers
/// consume. Y plane (w*h) followed by interleaved UV at half resolution.
/// </summary>
public static class Nv12Converter
{
    public static int BufferSize(int width, int height) => width * height * 3 / 2;

    public static unsafe void Convert(Frame src, Span<byte> nv12)
    {
        Validate(src, nv12.Length);
        fixed (byte* d = nv12) Convert(src, d);
    }

    /// <summary>Straight into <paramref name="nv12"/> (e.g. shared memory), two rows of pixels per task.</summary>
    public static unsafe void Convert(Frame src, byte* nv12, int length)
    {
        Validate(src, length);
        Convert(src, nv12);
    }

    private static void Validate(Frame src, int length)
    {
        if ((src.Width & 1) != 0 || (src.Height & 1) != 0) throw new ArgumentException("NV12 needs even dimensions.");
        if (length < BufferSize(src.Width, src.Height)) throw new ArgumentException("NV12 buffer too small.", nameof(length));
    }

    private static unsafe void Convert(Frame src, byte* nv12)
    {
        int w = src.Width, h = src.Height;
        var s = src.Data;
        int stride = src.Stride;
        var dst = (IntPtr)nv12;
        Parallel.For(0, h / 2, pair =>
        {
            byte* o = (byte*)dst;
            int y = pair * 2;
            // Y for both rows
            for (int r = y; r < y + 2; r++)
            {
                int si = r * stride, yi = r * w;
                for (int x = 0; x < w; x++, si += 4)
                    o[yi + x] = (byte)(((66 * s[si + 2] + 129 * s[si + 1] + 25 * s[si] + 128) >> 8) + 16);
            }
            // UV: average each 2x2 block
            int r0 = y * stride, r1 = r0 + stride, ui = w * h + pair * w;
            for (int x = 0; x < w; x += 2)
            {
                int a = r0 + x * 4, b = a + 4, c = r1 + x * 4, d = c + 4;
                int bb = (s[a] + s[b] + s[c] + s[d] + 2) >> 2;
                int gg = (s[a + 1] + s[b + 1] + s[c + 1] + s[d + 1] + 2) >> 2;
                int rr = (s[a + 2] + s[b + 2] + s[c + 2] + s[d + 2] + 2) >> 2;
                o[ui + x] = Clamp(((-38 * rr - 74 * gg + 112 * bb + 128) >> 8) + 128);
                o[ui + x + 1] = Clamp(((112 * rr - 94 * gg - 18 * bb + 128) >> 8) + 128);
            }
        });
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
