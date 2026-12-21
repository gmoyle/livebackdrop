namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// BGRA → NV12 (BT.601 limited range), the format virtual-camera drivers
/// consume. Y plane (w*h) followed by interleaved UV at half resolution.
/// </summary>
public static class Nv12Converter
{
    public static int BufferSize(int width, int height) => width * height * 3 / 2;

    public static void Convert(Frame src, Span<byte> nv12)
    {
        int w = src.Width, h = src.Height;
        if ((w & 1) != 0 || (h & 1) != 0) throw new ArgumentException("NV12 needs even dimensions.");
        if (nv12.Length < BufferSize(w, h)) throw new ArgumentException("NV12 buffer too small.", nameof(nv12));

        var s = src.Data;
        int stride = src.Stride;

        // Y plane
        for (int y = 0; y < h; y++)
        {
            int si = y * stride, yi = y * w;
            for (int x = 0; x < w; x++, si += 4)
                nv12[yi + x] = (byte)(((66 * s[si + 2] + 129 * s[si + 1] + 25 * s[si] + 128) >> 8) + 16);
        }

        // UV plane: average each 2x2 block
        int uvBase = w * h;
        for (int y = 0; y < h; y += 2)
        {
            int r0 = y * stride, r1 = r0 + stride, ui = uvBase + (y / 2) * w;
            for (int x = 0; x < w; x += 2)
            {
                int a = r0 + x * 4, b = a + 4, c = r1 + x * 4, d = c + 4;
                int bb = (s[a] + s[b] + s[c] + s[d] + 2) >> 2;
                int gg = (s[a + 1] + s[b + 1] + s[c + 1] + s[d + 1] + 2) >> 2;
                int rr = (s[a + 2] + s[b + 2] + s[c + 2] + s[d + 2] + 2) >> 2;
                nv12[ui + x] = Clamp(((-38 * rr - 74 * gg + 112 * bb + 128) >> 8) + 128);
                nv12[ui + x + 1] = Clamp(((112 * rr - 94 * gg - 18 * bb + 128) >> 8) + 128);
            }
        }
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
