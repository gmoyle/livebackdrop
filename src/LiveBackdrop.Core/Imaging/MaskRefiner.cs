namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Cleans up raw segmentation output before compositing:
/// temporal smoothing (kills edge flicker), then a small spatial feather.
/// </summary>
public sealed class MaskRefiner
{
    private float[]? _history;
    private byte[]? _scratch;

    /// <param name="smoothing">0-100: how much of the previous mask to keep each frame.</param>
    /// <param name="featherRadius">Box-blur radius applied to the mask, in mask pixels.</param>
    public void Refine(AlphaMask mask, int smoothing, int featherRadius)
    {
        var d = mask.Data;
        float keep = Math.Clamp(smoothing, 0, 95) / 100f;

        if (_history is null || _history.Length != d.Length)
        {
            _history = new float[d.Length];
            for (int i = 0; i < d.Length; i++) _history[i] = d[i];
        }
        else if (keep > 0)
        {
            var h = _history;
            for (int i = 0; i < d.Length; i++)
            {
                float v = h[i] * keep + d[i] * (1 - keep);
                h[i] = v;
                d[i] = (byte)(v + 0.5f);
            }
        }
        else
        {
            for (int i = 0; i < d.Length; i++) _history[i] = d[i];
        }

        if (featherRadius > 0)
        {
            if (_scratch is null || _scratch.Length < d.Length) _scratch = new byte[d.Length];
            BoxBlur.Apply(mask, _scratch, featherRadius, passes: 1);
        }
    }

    public void Reset() => _history = null;
}
