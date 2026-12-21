namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// An 8-bit coverage mask: 255 = person (foreground), 0 = background.
/// </summary>
public sealed class AlphaMask
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public AlphaMask(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width;
        Height = height;
        Data = new byte[checked(width * height)];
    }

    public void Fill(byte value) => Array.Fill(Data, value);

    public void CopyTo(AlphaMask destination)
    {
        if (destination.Width != Width || destination.Height != Height) throw new ArgumentException("Mask sizes differ.");
        Buffer.BlockCopy(Data, 0, destination.Data, 0, Data.Length);
    }

    public void MirrorHorizontally()
    {
        for (int y = 0; y < Height; y++) Array.Reverse(Data, y * Width, Width);
    }

    /// <summary>Bilinearly resamples <paramref name="source"/> into <paramref name="destination"/>.</summary>
    public static void Resize(AlphaMask source, AlphaMask destination)
    {
        if (source.Width == destination.Width && source.Height == destination.Height)
        {
            source.CopyTo(destination);
            return;
        }

        int sw = source.Width, sh = source.Height, dw = destination.Width, dh = destination.Height;
        var s = source.Data;
        var d = destination.Data;
        float sx = sw / (float)dw, sy = sh / (float)dh;

        Parallel.For(0, dh, y =>
        {
            float fy = Math.Clamp((y + 0.5f) * sy - 0.5f, 0, sh - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, sh - 1);
            float wy = fy - y0;
            int row = y * dw;
            for (int x = 0; x < dw; x++)
            {
                float fx = Math.Clamp((x + 0.5f) * sx - 0.5f, 0, sw - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, sw - 1);
                float wx = fx - x0;
                float top = s[y0 * sw + x0] + (s[y0 * sw + x1] - s[y0 * sw + x0]) * wx;
                float bot = s[y1 * sw + x0] + (s[y1 * sw + x1] - s[y1 * sw + x0]) * wx;
                d[row + x] = (byte)(top + (bot - top) * wy + 0.5f);
            }
        });
    }
}
