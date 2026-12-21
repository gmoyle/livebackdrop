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
/// Someone who touches or overlaps you merges into one shape with you. For
/// that, the guard keeps a slowly updated map of where you usually are. When
/// your shape suddenly grows while your usual area stays occupied (leaning
/// over empties it as much as it fills new space, so that doesn't count), the
/// biggest connected part far from your usual area is the other person. It's
/// removed until it has stayed a few seconds, like a separate shape. Small
/// additions, like a raised arm, are always kept. It can't tell two people
/// apart who arrive together, or someone who stands where you usually are.
/// </remarks>
public sealed class SubjectGuard
{
    private int _gw, _gh, _cell;
    private int[] _labels = Array.Empty<int>();
    private byte[] _grid = Array.Empty<byte>(), _you = Array.Empty<byte>();
    private float[] _stay = Array.Empty<float>();
    private float[] _home = Array.Empty<float>();   // 0..1: how much each cell has recently been you
    private float _homeSeconds;                      // how long the home map has been learning
    private readonly Stack<int> _stack = new();
    private long _lastMs = long.MinValue;
    private bool _haveYou;

    /// <summary>Seconds a separate, sizeable shape must stay before it's let in.</summary>
    public float JoinAfterSeconds { get; init; } = 4f;

    /// <summary>Shapes at least this fraction of your size can join (smaller ones never do).</summary>
    public float JoinMinimumSize { get; init; } = 0.35f;

    /// <summary>How many shapes were removed from the last mask.</summary>
    public int Removed { get; private set; }

    /// <summary>Whether the last mask had someone merged with you, removed.</summary>
    public bool RemovedMerged { get; private set; }

    /// <summary>A merged newcomer must be at least this fraction of your usual size (a raised arm is far smaller).</summary>
    public float MergedMinimumSize { get; init; } = 0.2f;

    public void Reset()
    {
        _haveYou = false;
        Array.Clear(_stay);
        Array.Clear(_home);
        _homeSeconds = 0;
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
        RemovedMerged = false;
        if (sizes.Count <= 2)
        {
            int only = sizes.Count == 2 ? 1 : 0;
            var merged = only != 0 ? MergedNewcomer(only, sizes[only], dt) : null;
            if (merged is not null) ClearCells(mask, merged, only);
            RememberYou(only, merged, dt);
            if (merged is null) DecayStay(dt, null);
            return;
        }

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
        var mergedIn = MergedNewcomer(you, sizes[you], dt);
        DecayStay(dt, (l) => l != you && !near[l] && sizes[l] >= sizes[you] * JoinMinimumSize, mergedIn);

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
        if (mergedIn is not null) ClearCells(mask, mergedIn, you);
        RememberYou(you, mergedIn, dt);
    }

    /// <summary>
    /// The cells of someone merged into your shape who hasn't stayed long enough,
    /// or null. Also counts up how long such cells have been there.
    /// </summary>
    private bool[]? MergedNewcomer(int you, int youSize, float dt)
    {
        if (_homeSeconds < 1.5f) return null; // still learning where you are
        float homeArea = 0; int strong = 0, strongHeld = 0;
        for (int i = 0; i < _home.Length; i++)
        {
            homeArea += _home[i];
            if (_home[i] > 0.6f) { strong++; if (_labels[i] == you) strongHeld++; }
        }
        if (homeArea < 4 || strong == 0) return null;
        // Grown a lot, while still where you usually are (not just moved).
        if (youSize < homeArea * (1 + MergedMinimumSize * 0.75f) || strongHeld < strong * 0.85f) return null;

        // The new part: your cells well outside your usual area; its biggest connected piece.
        var outside = new bool[_labels.Length];
        for (int i = 0; i < _labels.Length; i++) outside[i] = _labels[i] == you && _home[i] < 0.15f;
        var piece = LargestPiece(outside);
        if (piece is null) return null;
        int size = 0;
        float staySum = 0;
        for (int i = 0; i < piece.Length; i++) if (piece[i]) { size++; staySum += _stay[i]; }
        if (size < homeArea * MergedMinimumSize) return null;
        // Like a separate shape: someone who stays is joining you.
        for (int i = 0; i < piece.Length; i++) if (piece[i]) _stay[i] = Math.Min(_stay[i] + dt, 60);
        if (staySum / size >= JoinAfterSeconds) return null;
        RemovedMerged = true;
        return piece;
    }

    private bool[]? LargestPiece(bool[] cells)
    {
        var seen = new bool[cells.Length];
        bool[]? best = null; int bestSize = 0;
        for (int start = 0; start < cells.Length; start++)
        {
            if (!cells[start] || seen[start]) continue;
            var piece = new List<int>();
            seen[start] = true;
            _stack.Push(start);
            while (_stack.Count > 0)
            {
                int c = _stack.Pop();
                piece.Add(c);
                int cx = c % _gw, cy = c / _gw;
                for (int k = 0; k < 4; k++)
                {
                    int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= _gw || ny >= _gh) continue;
                    int ni = ny * _gw + nx;
                    if (!cells[ni] || seen[ni]) continue;
                    seen[ni] = true;
                    _stack.Push(ni);
                }
            }
            if (piece.Count > bestSize)
            {
                bestSize = piece.Count;
                best = new bool[cells.Length];
                foreach (var c in piece) best[c] = true;
            }
        }
        return best;
    }

    /// <summary>Clears the given cells, and a cell around them that isn't your usual area (soft edges).</summary>
    private void ClearCells(AlphaMask mask, bool[] cells, int you)
    {
        var d = mask.Data;
        int mw = mask.Width;
        for (int i = 0; i < cells.Length; i++)
        {
            if (!cells[i]) continue;
            int cx = i % _gw, cy = i / _gw;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= _gw || ny >= _gh) continue;
                    int ni = ny * _gw + nx;
                    if (!cells[ni] && _home[ni] >= 0.15f) continue; // don't eat into you
                    int x0 = nx * _cell, y0 = ny * _cell;
                    int x1 = Math.Min(mw, x0 + _cell), y1 = Math.Min(mask.Height, y0 + _cell);
                    for (int y = y0; y < y1; y++) Array.Clear(d, y * mw + x0, x1 - x0);
                }
        }
        Removed++;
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
        _home = new float[gw * gh];
        _homeSeconds = 0;
        _haveYou = false;
    }

    /// <param name="excluded">Cells of a merged newcomer: not you, so not learnt as your usual area.</param>
    private void RememberYou(int label, bool[]? excluded = null, float dt = 0)
    {
        for (int i = 0; i < _labels.Length; i++)
            _you[i] = (byte)(label != 0 && _labels[i] == label && (excluded is null || !excluded[i]) ? 1 : 0);
        _haveYou = label != 0;
        // Your usual area follows you over a couple of seconds (time constant ~1.5 s).
        float k = Math.Clamp(dt / 1.5f, 0, 1);
        if (_homeSeconds == 0 && label != 0) k = 1; // first sight
        for (int i = 0; i < _home.Length; i++) _home[i] += (_you[i] - _home[i]) * k;
        if (label != 0) _homeSeconds += dt;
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
    private void DecayStay(float dt, Func<int, bool>? candidate, bool[]? counted = null)
    {
        for (int i = 0; i < _stay.Length; i++)
        {
            if (counted is not null && counted[i]) continue; // already counted as a merged newcomer
            int l = _labels[i];
            if (l != 0 && candidate is not null && candidate(l)) _stay[i] = Math.Min(_stay[i] + dt, 60);
            else if (l == 0 || _home[i] >= 0.15f) _stay[i] = Math.Max(0, _stay[i] - dt * 4);
        }
    }
}
