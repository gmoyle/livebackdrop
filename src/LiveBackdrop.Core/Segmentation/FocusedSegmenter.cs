using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Segmentation;

/// <summary>A segmenter whose network can run at a fraction of its normal input size.</summary>
public interface IScalableSegmenter
{
    /// <summary>1 = the configured size. Changing it resets temporal state.</summary>
    double InputScale { get; set; }
}

/// <summary>A rectangle in frame pixels.</summary>
public readonly record struct FocusRegion(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long Area => (long)Width * Height;
    public bool Contains(FocusRegion r) => r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;
    public static FocusRegion Full(int w, int h) => new(0, 0, w, h);
}

/// <summary>
/// Decides which part of the frame the AI needs to look at: the box around
/// the person plus a margin, kept at the frame's aspect ratio and changed
/// only when needed (each change resets the network's temporal state). It
/// goes back to the whole frame when the person reaches the edge of the box,
/// when something moves outside it (someone walking in), or when nobody is
/// found.
/// </summary>
public sealed class FocusTracker
{
    private const int GridW = 48, GridH = 27;
    private readonly int _w, _h;
    private readonly float[] _ref = new float[GridW * GridH];
    private readonly float[] _now = new float[GridW * GridH];
    private readonly float[] _activity = new float[GridW * GridH];
    private bool _haveRef;
    private int _calm, _holdFull;

    public int FrameWidth => _w;
    public int FrameHeight => _h;

    /// <summary>Smallest focus box, as a fraction of the frame height.</summary>
    public double MinimumFraction { get; init; } = 0.45;

    /// <summary>Boxes bigger than this fraction of the frame area just use the whole frame.</summary>
    public double FullAbove { get; init; } = 0.75;

    public FocusRegion Current { get; private set; }

    /// <summary>How many times the region changed (each resets the network's memory).</summary>
    public int Changes { get; private set; }

    public FocusTracker(int frameWidth, int frameHeight)
    {
        _w = frameWidth;
        _h = frameHeight;
        Current = FocusRegion.Full(_w, _h);
    }

    public bool IsFull => Current.Width >= _w && Current.Height >= _h;

    public void Reset()
    {
        Current = FocusRegion.Full(_w, _h);
        _haveRef = false;
        _calm = _holdFull = 0;
        Array.Clear(_activity);
    }

    /// <summary>Learns from the mask the AI just produced (full-frame coordinates) for the frame it ran on.</summary>
    public void Observe(Frame frame, AlphaMask mask)
    {
        var used = Current;
        bool movedOutside = UpdateMotion(frame, used);
        var box = PersonBox(mask);
        FocusRegion next;
        if (box is null) next = FocusRegion.Full(_w, _h);
        else if (!IsFull && (TouchesEdge(box.Value, used) || movedOutside))
        {
            next = FocusRegion.Full(_w, _h);
            _holdFull = 15; // look at everything for a moment before zooming back in
        }
        else
        {
            var want = Fit(box.Value);
            // Hysteresis: keep the current box while it still holds you comfortably.
            if (!IsFull && used.Contains(want) && used.Area <= want.Area * 1.8) next = used;
            else next = want;
        }
        // Don't zoom back in until the person has been found in the same place twice.
        if (IsFull && next != Current)
        {
            if (_holdFull > 0) { _holdFull--; next = Current; }
            else if (++_calm < 2) next = Current;
        }
        else _calm = 0;
        if (next != Current) { Current = next; Changes++; _calm = 0; }
    }

    private FocusRegion? PersonBox(AlphaMask mask)
    {
        int mw = mask.Width, mh = mask.Height;
        var d = mask.Data;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, count = 0;
        const int step = 2;
        for (int y = 0; y < mh; y += step)
        {
            int row = y * mw;
            for (int x = 0; x < mw; x += step)
            {
                if (d[row + x] < 96) continue;
                count++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }
        // Too few pixels to be a person: treat as nobody.
        if (count * step * step < mw * mh / 400) return null;
        double sx = _w / (double)mw, sy = _h / (double)mh;
        return new FocusRegion((int)(minX * sx), (int)(minY * sy), (int)((maxX - minX + step) * sx), (int)((maxY - minY + step) * sy));
    }

    private bool TouchesEdge(FocusRegion box, FocusRegion used)
    {
        int mx = Math.Max(2, used.Width / 40), my = Math.Max(2, used.Height / 40);
        if (box.X - used.X < mx && used.X > 0) return true;
        if (used.Right - box.Right < mx && used.Right < _w) return true;
        if (box.Y - used.Y < my && used.Y > 0) return true;
        if (used.Bottom - box.Bottom < my && used.Bottom < _h) return true;
        return false;
    }

    /// <summary>The box with room to move, at the frame's aspect ratio, inside the frame.</summary>
    private FocusRegion Fit(FocusRegion box)
    {
        double padX = box.Width * 0.25 + _w * 0.04, padTop = box.Height * 0.15 + _h * 0.04;
        double left = box.X - padX, right = box.Right + padX, top = box.Y - padTop;
        double bottom = box.Bottom >= _h * 0.9 ? _h : box.Bottom + padTop; // bodies continue off the bottom
        double w = right - left, h = bottom - top;
        double aspect = _w / (double)_h;
        h = Math.Max(h, _h * MinimumFraction);
        if (w / h < aspect) w = h * aspect; else h = w / aspect;
        if (w >= _w || h >= _h || w * h > (double)_w * _h * FullAbove) return FocusRegion.Full(_w, _h);
        double cx = (left + right) / 2;
        double x = Math.Clamp(cx - w / 2, 0, _w - w);
        // Keep the bottom anchored where the person is; grow upwards.
        double y = Math.Clamp(Math.Max(bottom, top + h) - h, 0, _h - h);
        int ix = (int)x & ~1, iy = (int)y & ~1, iw = Math.Min(_w - ix, ((int)Math.Ceiling(w) + 1) & ~1), ih = Math.Min(_h - iy, ((int)Math.Ceiling(h) + 1) & ~1);
        return new FocusRegion(ix, iy, iw, ih);
    }

    /// <summary>Coarse luma grid; true if a part of the frame outside the box changed a lot.</summary>
    private bool UpdateMotion(Frame frame, FocusRegion used)
    {
        var s = frame.Data;
        int fw = frame.Width, fh = frame.Height;
        for (int gy = 0; gy < GridH; gy++)
        {
            for (int gx = 0; gx < GridW; gx++)
            {
                float sum = 0;
                for (int k = 0; k < 4; k++)
                {
                    int x = Math.Min(fw - 1, (int)((gx + 0.25 + (k & 1) * 0.5) * fw / GridW));
                    int y = Math.Min(fh - 1, (int)((gy + 0.25 + (k >> 1) * 0.5) * fh / GridH));
                    int i = (y * fw + x) * 4;
                    sum += (s[i] * 29 + s[i + 1] * 150 + s[i + 2] * 77) >> 8;
                }
                _now[gy * GridW + gx] = sum / 4;
            }
        }
        if (!_haveRef)
        {
            Array.Copy(_now, _ref, _now.Length);
            _haveRef = true;
            return false;
        }
        int outside = 0, changed = 0;
        for (int gy = 0; gy < GridH; gy++)
        {
            int cy = (int)((gy + 0.5) * _h / GridH);
            for (int gx = 0; gx < GridW; gx++)
            {
                int cx = (int)((gx + 0.5) * _w / GridW);
                int i = gy * GridW + gx;
                bool inside = cx >= used.X && cx < used.Right && cy >= used.Y && cy < used.Bottom;
                float diff = Math.Abs(_now[i] - _ref[i]);
                bool moved = diff > 28;
                // Cells that keep changing (a TV, a fan, leaves outside a window) aren't news.
                bool noisy = _activity[i] > 0.3f;
                _activity[i] += ((moved ? 1f : 0f) - _activity[i]) * 0.05f;
                if (!inside && !noisy)
                {
                    outside++;
                    if (moved) changed++;
                }
                // Follow slow lighting changes everywhere; the person's area is always moving anyway.
                _ref[i] += (_now[i] - _ref[i]) * (diff > 28 ? 0.05f : 0.2f);
            }
        }
        return outside > 0 && changed >= Math.Max(2, outside / 50);
    }
}

/// <summary>
/// Runs the AI only on the part of the picture around you (see
/// <see cref="FocusTracker"/>). With a scalable network, the network also runs
/// at a proportionally smaller size, so the detail on you is unchanged and the
/// work drops with the area: sitting at a desk, typically to a third or half.
/// </summary>
public sealed class FocusedSegmenter : ISegmenter
{
    private readonly ISegmenter _inner;
    private FocusTracker? _tracker;
    private Frame? _crop;
    private AlphaMask? _cropMask;
    private FocusRegion _cropFor;

    public FocusedSegmenter(ISegmenter inner) => _inner = inner;

    public string Description => _inner.Description + (_tracker is { IsFull: false } t ? $" · focused {t.Current.Width}x{t.Current.Height}" : " · focused");

    /// <summary>The region the next frame will be segmented in (for tests and status).</summary>
    public FocusRegion? Region => _tracker?.Current;

    public void Segment(Frame frame, AlphaMask mask)
    {
        if (_tracker is null || _tracker.FrameWidth != frame.Width || _tracker.FrameHeight != frame.Height)
        {
            _tracker = new FocusTracker(frame.Width, frame.Height);
            _crop = null;
        }
        var region = _tracker.Current;

        if (_tracker.IsFull)
        {
            SetScale(1);
            _inner.Segment(frame, mask);
        }
        else
        {
            if (_crop is null || _cropFor != region)
            {
                _crop = new Frame(region.Width, region.Height);
                int mw = Math.Max(2, region.Width * mask.Width / frame.Width), mh = Math.Max(2, region.Height * mask.Height / frame.Height);
                _cropMask = new AlphaMask(mw, mh);
                _cropFor = region;
            }
            SetScale(Math.Sqrt(region.Area / ((double)frame.Width * frame.Height)));
            CopyRegion(frame, region, _crop);
            _inner.Segment(_crop, _cropMask!);
            Paste(_cropMask!, region, frame, mask);
        }

        var before = _tracker.Current;
        _tracker.Observe(frame, mask);
        if (_tracker.Current != before) _inner.Reset(); // the picture moved under the network's memory
    }

    private void SetScale(double s)
    {
        if (_inner is not IScalableSegmenter sc) return;
        double q = Math.Clamp(Math.Ceiling(s * 8) / 8, 0.375, 1.0); // a few sizes, so the GPU can cache them
        if (Math.Abs(sc.InputScale - q) > 1e-6) sc.InputScale = q;
    }

    private static void CopyRegion(Frame src, FocusRegion r, Frame dst)
    {
        int rowBytes = r.Width * 4;
        for (int y = 0; y < r.Height; y++)
            Buffer.BlockCopy(src.Data, ((r.Y + y) * src.Width + r.X) * 4, dst.Data, y * rowBytes, rowBytes);
        dst.TimestampMs = src.TimestampMs;
    }

    /// <summary>Places the region's mask into the full mask; everything outside is background.</summary>
    private static void Paste(AlphaMask small, FocusRegion r, Frame frame, AlphaMask full)
    {
        Array.Clear(full.Data);
        int fw = full.Width, fh = full.Height;
        int x0 = r.X * fw / frame.Width, y0 = r.Y * fh / frame.Height;
        int x1 = Math.Min(fw, r.Right * fw / frame.Width), y1 = Math.Min(fh, r.Bottom * fh / frame.Height);
        int w = x1 - x0, h = y1 - y0;
        if (w <= 0 || h <= 0) return;
        var s = small.Data;
        var d = full.Data;
        for (int y = 0; y < h; y++)
        {
            int sy = Math.Min(small.Height - 1, y * small.Height / h);
            int srow = sy * small.Width, drow = (y0 + y) * fw + x0;
            if (small.Width == w) Buffer.BlockCopy(s, srow, d, drow, w);
            else for (int x = 0; x < w; x++) d[drow + x] = s[srow + Math.Min(small.Width - 1, x * small.Width / w)];
        }
    }

    public void Reset()
    {
        _tracker?.Reset();
        _crop = null;
        _inner.Reset();
    }

    public void Dispose() => _inner.Dispose();
}
