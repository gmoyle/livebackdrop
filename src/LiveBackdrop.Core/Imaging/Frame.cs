namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// A tightly packed 32-bit BGRA image (stride = width * 4). This is the one
/// pixel format the whole pipeline speaks: FFmpeg decodes straight into it, the
/// compositor works in it, and sinks convert from it.
/// </summary>
/// <remarks>
/// Frames are deliberately mutable, reusable buffers. The render loop owns a
/// handful of them and copies into them each tick, so the steady state does no
/// large allocations (a 720p frame is 3.6 MB and would otherwise churn the
/// large-object heap 30 times a second).
/// </remarks>
public sealed class Frame
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    /// <summary>Monotonic capture time in <see cref="Environment.TickCount64"/> milliseconds.</summary>
    public long TimestampMs { get; set; }

    public Frame(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Frame dimensions must be positive.");
        Width = width;
        Height = height;
        Data = new byte[checked(width * height * 4)];
    }

    public int Stride => Width * 4;
    public int ByteLength => Data.Length;

    public bool SameSizeAs(Frame other) => other.Width == Width && other.Height == Height;

    public void CopyTo(Frame destination)
    {
        if (!SameSizeAs(destination)) throw new ArgumentException("Frame sizes differ.", nameof(destination));
        Buffer.BlockCopy(Data, 0, destination.Data, 0, Data.Length);
        destination.TimestampMs = TimestampMs;
    }

    public void CopyFrom(ReadOnlySpan<byte> bgra)
    {
        if (bgra.Length != Data.Length) throw new ArgumentException($"Expected {Data.Length} bytes, got {bgra.Length}.", nameof(bgra));
        bgra.CopyTo(Data);
    }

    public Frame Clone()
    {
        var f = new Frame(Width, Height);
        CopyTo(f);
        return f;
    }

    public void Fill(byte b, byte g, byte r, byte a = 255)
    {
        var px = new byte[] { b, g, r, a };
        var span = Data.AsSpan();
        for (int i = 0; i < span.Length; i += 4) px.CopyTo(span.Slice(i, 4));
    }

    /// <summary>A calm dark vertical gradient used when no background is available at all.</summary>
    public static Frame CreateDefaultBackdrop(int width, int height)
    {
        var f = new Frame(width, height);
        var d = f.Data;
        for (int y = 0; y < height; y++)
        {
            float t = height == 1 ? 0 : y / (float)(height - 1);
            byte r = (byte)(28 + 18 * t), g = (byte)(34 + 22 * t), b = (byte)(48 + 30 * t);
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                d[i] = b; d[i + 1] = g; d[i + 2] = r; d[i + 3] = 255;
            }
        }
        return f;
    }
}
