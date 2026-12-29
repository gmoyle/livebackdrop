namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Scales a low-resolution cut-out up to the camera's resolution along the
/// edges in the camera picture (the fast guided filter, He &amp; Sun 2015),
/// instead of plain bilinear scaling, so hair and outlines stay crisp when the
/// AI ran at a fraction of the size.
/// </summary>
/// <remarks>
/// At low resolution, each neighbourhood fits alpha ≈ a·colour + b (a is an
/// RGB vector, so you and a room of the same brightness but a different colour
/// still separate); a and b are smoothed, scaled up bilinearly, and applied to
/// the full-resolution colour. Where the picture is flat (inside you, inside the
/// room) a ≈ 0 and the result is the plain upscale; at an edge between you and
/// the room, the full-resolution edge decides where alpha changes.
/// </remarks>
public sealed class GuidedUpsampler
{
    /// <summary>Neighbourhood radius, in low-resolution pixels.</summary>
    public int Radius { get; set; } = 2;
    /// <summary>Regularisation: larger keeps more of the plain upscale (and less camera noise).</summary>
    public float Epsilon { get; set; } = 0.0015f;

    private int _w, _h;
    private float[][] _m = Array.Empty<float[]>();   // box-filtered: R G B p, RR RG RB GG GB BB, Rp Gp Bp
    private float[][] _ab = Array.Empty<float[]>();  // aR aG aB b
    private float[][] _tmp = Array.Empty<float[]>();

    /// <param name="lowRgb">The picture the AI saw: planar R, G, B, 0..1, at <paramref name="low"/>'s size (the AI's input tensor).</param>
    /// <param name="low">The AI's cut-out.</param>
    /// <param name="guide">The full-resolution picture the cut-out belongs to.</param>
    /// <param name="output">Same size as <paramref name="guide"/>.</param>
    public void Upsample(ReadOnlyMemory<float> lowRgb, AlphaMask low, Frame guide, AlphaMask output)
    {
        int lw = low.Width, lh = low.Height, ln = lw * lh;
        if (lowRgb.Length < 3 * ln) throw new ArgumentException("The picture must match the low-resolution mask.", nameof(lowRgb));
        if (output.Width != guide.Width || output.Height != guide.Height) throw new ArgumentException("Output must match the guide.", nameof(output));

        // The fit runs at half the AI's size when that's still big enough: the full-resolution
        // step places the edge, so this costs little precision and saves three quarters of the work.
        int f = Math.Min(lw, lh) >= 2 * MinFitSize ? 2 : 1;
        int w = lw / f, h = lh / f, n = w * h;
        if (w != _w || h != _h) Allocate(w, h);

        const float inv = 1f / 255f;
        var m = _m;
        var lowData = low.Data;
        float area = 1f / (f * f);
        Parallel.For(0, h, y =>
        {
            var src = lowRgb.Span;
            for (int x = 0; x < w; x++)
            {
                float r = 0, g = 0, b = 0, p = 0;
                for (int dy = 0; dy < f; dy++)
                    for (int dx = 0; dx < f; dx++)
                    {
                        int s0 = (y * f + dy) * lw + x * f + dx;
                        r += src[s0]; g += src[ln + s0]; b += src[2 * ln + s0]; p += lowData[s0];
                    }
                r *= area; g *= area; b *= area; p *= area * inv;
                int k = y * w + x;
                m[0][k] = r; m[1][k] = g; m[2][k] = b; m[3][k] = p;
                m[4][k] = r * r; m[5][k] = r * g; m[6][k] = r * b; m[7][k] = g * g; m[8][k] = g * b; m[9][k] = b * b;
                m[10][k] = r * p; m[11][k] = g * p; m[12][k] = b * p;
            }
        });
        int rad = Math.Max(1, (Radius + f - 1) / f);
        Parallel.For(0, m.Length, c => Box(m[c], rad, _tmp[c]));

        float eps = Epsilon;
        var ab = _ab;
        Parallel.For(0, h, y =>
        {
            for (int k = y * w, end = k + w; k < end; k++)
            {
                float mr = m[0][k], mg = m[1][k], mb = m[2][k], mp = m[3][k];
                // Covariance of the colour (plus eps on the diagonal), and of colour with alpha.
                float s00 = m[4][k] - mr * mr + eps, s01 = m[5][k] - mr * mg, s02 = m[6][k] - mr * mb;
                float s11 = m[7][k] - mg * mg + eps, s12 = m[8][k] - mg * mb, s22 = m[9][k] - mb * mb + eps;
                float cr = m[10][k] - mr * mp, cg = m[11][k] - mg * mp, cb = m[12][k] - mb * mp;
                // Symmetric 3x3 inverse (adjugate / determinant).
                float i00 = s11 * s22 - s12 * s12, i01 = s02 * s12 - s01 * s22, i02 = s01 * s12 - s02 * s11;
                float i11 = s00 * s22 - s02 * s02, i12 = s01 * s02 - s00 * s12, i22 = s00 * s11 - s01 * s01;
                float id = 1f / (s00 * i00 + s01 * i01 + s02 * i02);
                float ar = (i00 * cr + i01 * cg + i02 * cb) * id;
                float ag = (i01 * cr + i11 * cg + i12 * cb) * id;
                float abl = (i02 * cr + i12 * cg + i22 * cb) * id;
                ab[0][k] = ar * inv; ab[1][k] = ag * inv; ab[2][k] = abl * inv; // per 0..255 colour step
                ab[3][k] = mp - ar * mr - ag * mg - abl * mb;
            }
        });
        Parallel.For(0, 4, c => Box(ab[c], rad, _tmp[c]));

        // Full resolution: a and b scaled up bilinearly, applied to the picture's own colour.
        // Columns' sample positions are worked out once; each output row first blends its two
        // source rows, then each pixel only blends horizontally.
        int dw = output.Width, dh = output.Height;
        if (_cols.Length != dw || _colsFor != w) PrepareColumns(dw, w);
        float sy = h / (float)dh;
        var cx0 = _cols; var cwx = _colW;
        var px = guide.Data; var d = output.Data;
        Parallel.For(0, dh, () => new float[4 * w], (y, _, line) =>
        {
            float fy = Math.Clamp((y + 0.5f) * sy - 0.5f, 0, h - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, h - 1);
            float wy = fy - y0, wy0 = 1 - wy;
            int r0 = y0 * w, r1 = y1 * w;
            for (int c = 0; c < 4; c++)
            {
                var a = ab[c];
                int o = c * w;
                for (int x = 0; x < w; x++) line[o + x] = a[r0 + x] * wy0 + a[r1 + x] * wy;
            }
            int row = y * dw, gi = row * 4;
            for (int x = 0; x < dw; x++, gi += 4)
            {
                int x0 = cx0[x];
                int x1 = x0 + 1 < w ? x0 + 1 : x0;
                float wx = cwx[x], wx0 = 1 - wx;
                float ar = line[x0] * wx0 + line[x1] * wx;
                float ag = line[w + x0] * wx0 + line[w + x1] * wx;
                float abl = line[2 * w + x0] * wx0 + line[2 * w + x1] * wx;
                float b = line[3 * w + x0] * wx0 + line[3 * w + x1] * wx;
                float q = ar * px[gi + 2] + ag * px[gi + 1] + abl * px[gi] + b;
                d[row + x] = q <= 0 ? (byte)0 : q >= 1 ? (byte)255 : (byte)(q * 255f + 0.5f);
            }
            return line;
        }, _ => { });
    }

    /// <summary>The fit's resolution never drops below this (short side), so small crops keep detail.</summary>
    private const int MinFitSize = 72;

    private int[] _cols = Array.Empty<int>();
    private float[] _colW = Array.Empty<float>();
    private int _colsFor;

    private void PrepareColumns(int dw, int w)
    {
        _cols = new int[dw];
        _colW = new float[dw];
        float sx = w / (float)dw;
        for (int x = 0; x < dw; x++)
        {
            float fx = Math.Clamp((x + 0.5f) * sx - 0.5f, 0, w - 1);
            _cols[x] = (int)fx;
            _colW[x] = fx - (int)fx;
        }
        _colsFor = w;
    }

    private void Allocate(int w, int h)
    {
        _w = w; _h = h;
        int n = w * h;
        // Kept when the size goes down: it changes whenever the view of the person zooms in or out.
        if (_m.Length > 0 && _m[0].Length >= n) return;
        _m = Enumerable.Range(0, 13).Select(_ => new float[n]).ToArray();
        _ab = Enumerable.Range(0, 4).Select(_ => new float[n]).ToArray();
        _tmp = Enumerable.Range(0, 13).Select(_ => new float[n]).ToArray();
    }

    /// <summary>Mean over a (2r+1)² window; at the edges, over the part of the window that fits.</summary>
    private void Box(float[] v, int r, float[] t)
    {
        int w = _w, h = _h;
        // Horizontal: running sum along each row, into t.
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            float sum = 0; int count = 0;
            for (int x = 0; x <= Math.Min(r, w - 1); x++) { sum += v[row + x]; count++; }
            for (int x = 0; x < w; x++)
            {
                t[row + x] = sum / count;
                int add = x + r + 1, rem = x - r;
                if (add < w) { sum += v[row + add]; count++; }
                if (rem >= 0) { sum -= v[row + rem]; count--; }
            }
        }
        // Vertical: a running sum per column, moved down a row at a time (row-major, cache friendly).
        var col = new float[w];
        int rows = 0;
        for (int y = 0; y <= Math.Min(r, h - 1); y++) { Add(col, t, y * w, w, 1); rows++; }
        for (int y = 0; y < h; y++)
        {
            float k = 1f / rows;
            int row = y * w;
            for (int x = 0; x < w; x++) v[row + x] = col[x] * k;
            int add = y + r + 1, rem = y - r;
            if (add < h) { Add(col, t, add * w, w, 1); rows++; }
            if (rem >= 0) { Add(col, t, rem * w, w, -1); rows--; }
        }
    }

    private static void Add(float[] col, float[] src, int offset, int w, float sign)
    {
        if (sign > 0) for (int x = 0; x < w; x++) col[x] += src[offset + x];
        else for (int x = 0; x < w; x++) col[x] -= src[offset + x];
    }
}
