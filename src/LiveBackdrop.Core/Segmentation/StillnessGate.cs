using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Segmentation;

/// <summary>
/// Skips the AI when the picture hasn't changed since it last ran: the last
/// mask is reused instead. Sitting still in a meeting (listening, reading)
/// is most of the time, so this saves a lot of work with no visible change.
/// It compares a coarse, noise-averaged brightness grid against the frame
/// the AI last saw (not the previous frame), so slow drift still adds up and
/// triggers a run. It also runs at least once a second regardless.
/// </summary>
public sealed class StillnessGate : ISegmenter
{
    private const int GridW = 64, GridH = 36;
    private readonly ISegmenter _inner;
    private readonly Func<long> _clock;
    private readonly float[] _seen = new float[GridW * GridH];
    private readonly float[] _now = new float[GridW * GridH];
    private AlphaMask? _last;
    private long _lastRunMs;
    private bool _haveSeen;

    /// <summary>Brightness change (0..255) that counts as movement in one cell.</summary>
    public float CellThreshold { get; init; } = 10;

    /// <summary>Fraction of cells that must move for the AI to run.</summary>
    public double MovingFraction { get; init; } = 0.004;

    /// <summary>Longest a mask is reused for.</summary>
    public TimeSpan MaxReuse { get; init; } = TimeSpan.FromSeconds(1);

    public int Runs { get; private set; }
    public int Skips { get; private set; }

    public StillnessGate(ISegmenter inner, Func<long>? clockMs = null)
    {
        _inner = inner;
        _clock = clockMs ?? (() => Environment.TickCount64);
    }

    public string Description => _inner.Description;

    public void Segment(Frame frame, AlphaMask mask)
    {
        Sample(frame);
        long now = _clock();
        bool sameShape = _last is not null && _last.Width == mask.Width && _last.Height == mask.Height;
        if (sameShape && _haveSeen && now - _lastRunMs < MaxReuse.TotalMilliseconds && !Moved())
        {
            _last!.CopyTo(mask);
            Skips++;
            return;
        }

        _inner.Segment(frame, mask);
        Runs++;
        _lastRunMs = now;
        Array.Copy(_now, _seen, _now.Length);
        _haveSeen = true;
        if (!sameShape) _last = new AlphaMask(mask.Width, mask.Height);
        mask.CopyTo(_last!);
    }

    private bool Moved()
    {
        int moving = 0, limit = Math.Max(1, (int)(_now.Length * MovingFraction));
        for (int i = 0; i < _now.Length; i++)
            if (Math.Abs(_now[i] - _seen[i]) > CellThreshold && ++moving >= limit) return true;
        return false;
    }

    /// <summary>Average of a 4×4 block of pixels at each grid point, which flattens camera noise.</summary>
    private void Sample(Frame frame)
    {
        var s = frame.Data;
        int fw = frame.Width, fh = frame.Height;
        int bw = Math.Max(1, Math.Min(4, fw / GridW)), bh = Math.Max(1, Math.Min(4, fh / GridH));
        for (int gy = 0; gy < GridH; gy++)
        {
            int y0 = Math.Min(fh - bh, (int)((gy + 0.5) * fh / GridH) - bh / 2);
            for (int gx = 0; gx < GridW; gx++)
            {
                int x0 = Math.Min(fw - bw, (int)((gx + 0.5) * fw / GridW) - bw / 2);
                int sum = 0;
                for (int y = y0; y < y0 + bh; y++)
                {
                    int i = (y * fw + x0) * 4;
                    for (int x = 0; x < bw; x++, i += 4) sum += s[i] * 29 + s[i + 1] * 150 + s[i + 2] * 77;
                }
                _now[gy * GridW + gx] = sum / (256f * bw * bh);
            }
        }
    }

    public void Reset()
    {
        _haveSeen = false;
        _last = null;
        _inner.Reset();
    }

    public void Dispose() => _inner.Dispose();
}
