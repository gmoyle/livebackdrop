namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Keeps people walking behind you out of the picture. The cut-out is split
/// into separate shapes on a coarse grid. "You" is the shape that best
/// overlaps you in the previous frame (or the largest, to begin with). Shapes
/// close to you (a hand holding something up) are kept. Other shapes are
/// removed, unless one is big and stays put for a few seconds: that's
/// someone joining you on the call, not someone passing by.
/// </summary>
/// <remarks>
/// Someone who touches or overlaps your silhouette is one shape with you and
/// can't be separated this way.
/// </remarks>
public sealed class SubjectGuard
{
    private int _gw, _gh, _cell;
    private int[] _labels = Array.Empty<int>();
    private byte[] _grid = Array.Empty<byte>(), _you = Array.Empty<byte>();
    private float[] _stay = Array.Empty<float>();
    private readonly Stack<int> _stack = new();
    private long _lastMs = long.MinValue;
    private bool _haveYou;

    /// <summary>Seconds a separate, sizeable shape must stay before it's let in.</summary>
    public float JoinAfterSeconds { get; init; } = 4f;

    /// <summary>Shapes at least this fraction of your size can join (smaller ones never do).</summary>
    public float JoinMinimumSize { get; init; } = 0.35f;

    /// <summary>How many shapes were removed from the last mask.</summary>
    public int Removed { get; private set; }

    public void Reset()
    {
        _haveYou = false;
        Array.Clear(_stay);
        _lastMs = long.MinValue;
    }

    public void Apply(AlphaMask mask, long nowMs)
    {
        Prepare(mask);
        float dt = _lastMs == long.MinValue ? 0 : Math.Clamp((nowMs - _lastMs) / 1000f, 0, 0.5f);
        _lastMs = nowMs;

        // 1. Coarse binary grid: a cell is "on" if most of it is covered.
        var d = mask.Data;
        int mw = mask.Width;
        for (int gy = 0; gy < _gh; gy++)
            for (int gx = 0; gx < _gw; gx++)
            {
                int x0 = gx * _cell, y0 = gy * _cell, sum = 0, n = 0;
                for (int y = y0; y < Math.Min(mask.Height, y0 + _cell); y += 2)
                    for (int x = x0; x < Math.Min(mw, x0 + _cell); x += 2) { sum += d[y * mw + x]; n++; }
                _grid[gy * _gw + gx] = (byte)(n > 0 && sum / n >= 100 ? 1 : 0);
            }

        // 2. Label the shapes.
        Array.Clear(_labels);
        var sizes = new List<int> { 0 };
        for (int i = 0; i < _grid.Length; i++)
        {
            if (_grid[i] == 0 || _labels[i] != 0) continue;
            int label = sizes.Count, size = 0;
            _labels[i] = label;
            _stack.Push(i);
            while (_stack.Count > 0)
            {
                int c = _stack.Pop();
                size++;
                int cx = c % _gw, cy = c / _gw;
                for (int k = 0; k < 4; k++)
                {
                    int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= _gw || ny >= _gh) continue;
                    int ni = ny * _gw + nx;
                    if (_grid[ni] == 0 || _labels[ni] != 0) continue;
                    _labels[ni] = label;
                    _stack.Push(ni);
                }
            }
            sizes.Add(size);
        }
        Removed = 0;
        if (sizes.Count <= 2) { RememberYou(sizes.Count == 2 ? 1 : 0); DecayStay(dt, null); return; }

        // 3. Which shape is you: most overlap with you last time, else the largest.
        int you = 0;
        if (_haveYou)
        {
            var overlap = new int[sizes.Count];
            for (int i = 0; i < _labels.Length; i++) if (_labels[i] != 0 && _you[i] != 0) overlap[_labels[i]]++;
            for (int l = 1; l < sizes.Count; l++) if (overlap[l] > overlap[you]) you = l;
        }
        if (you == 0) for (int l = 1; l < sizes.Count; l++) if (sizes[l] > sizes[you]) you = l;

        // 4. Keep you, shapes near you, and big shapes that have stayed.
        int reach = Math.Max(1, _gw / 25); // ~4% of the width
        var keep = new bool[sizes.Count];
        keep[you] = true;
        var near = Near(you, reach);
        for (int l = 1; l < sizes.Count; l++)
        {
            if (l == you) continue;
            if (near[l]) { keep[l] = true; continue; }
            if (sizes[l] >= sizes[you] * JoinMinimumSize && MeanStay(l) >= JoinAfterSeconds) keep[l] = true;
        }
        DecayStay(dt, (l) => l != you && !near[l] && sizes[l] >= sizes[you] * JoinMinimumSize);

        // 5. Clear what isn't kept, a cell wider so soft edges go too.
        var drop = new bool[_grid.Length];
        for (int i = 0; i < _labels.Length; i++)
        {
            int l = _labels[i];
            if (l == 0 || keep[l]) continue;
            int cx = i % _gw, cy = i / _gw;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= _gw || ny >= _gh) continue;
                    int ni = ny * _gw + nx;
                    if (_labels[ni] == 0 || !keep[_labels[ni]]) drop[ni] = true;
                }
        }
        for (int l = 1; l < sizes.Count; l++) if (!keep[l]) Removed++;
        for (int i = 0; i < drop.Length; i++)
        {
            if (!drop[i]) continue;
            int x0 = i % _gw * _cell, y0 = i / _gw * _cell;
            int x1 = Math.Min(mw, x0 + _cell), y1 = Math.Min(mask.Height, y0 + _cell);
            for (int y = y0; y < y1; y++) Array.Clear(d, y * mw + x0, x1 - x0);
        }
        RememberYou(you);
    }

    private void Prepare(AlphaMask mask)
    {
        int cell = Math.Max(2, mask.Width / 96);
        int gw = (mask.Width + cell - 1) / cell, gh = (mask.Height + cell - 1) / cell;
        if (gw == _gw && gh == _gh && cell == _cell) return;
        _cell = cell; _gw = gw; _gh = gh;
        _labels = new int[gw * gh];
        _grid = new byte[gw * gh];
        _you = new byte[gw * gh];
        _stay = new float[gw * gh];
        _haveYou = false;
    }

    private void RememberYou(int label)
    {
        for (int i = 0; i < _labels.Length; i++) _you[i] = (byte)(label != 0 && _labels[i] == label ? 1 : 0);
        _haveYou = label != 0;
    }

    private bool[] Near(int you, int reach)
    {
        var near = new bool[_labels.Length == 0 ? 1 : _labels.Max() + 1];
        for (int i = 0; i < _labels.Length; i++)
        {
            if (_labels[i] != you) continue;
            int cx = i % _gw, cy = i / _gw;
            for (int dy = -reach; dy <= reach; dy++)
                for (int dx = -reach; dx <= reach; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= _gw || ny >= _gh) continue;
                    int l = _labels[ny * _gw + nx];
                    if (l != 0) near[l] = true;
                }
        }
        return near;
    }

    private float MeanStay(int label)
    {
        float sum = 0; int n = 0;
        for (int i = 0; i < _labels.Length; i++) if (_labels[i] == label) { sum += _stay[i]; n++; }
        return n == 0 ? 0 : sum / n;
    }

    /// <summary>Cells of candidate shapes count up the time they've been occupied; everything else resets quickly.</summary>
    private void DecayStay(float dt, Func<int, bool>? candidate)
    {
        for (int i = 0; i < _stay.Length; i++)
        {
            int l = _labels[i];
            if (l != 0 && candidate is not null && candidate(l)) _stay[i] = Math.Min(_stay[i] + dt, 60);
            else if (l == 0) _stay[i] = Math.Max(0, _stay[i] - dt * 4);
        }
    }
}
