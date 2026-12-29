using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Tests;

/// <summary>The upsampler keeps its working arrays when the AI's view gets smaller, so nothing of the larger one may show.</summary>
public class GuidedUpsamplerReuseTests
{
    private static byte[] Run(GuidedUpsampler up, int w, int h, int seed)
    {
        var random = new Random(seed);
        var rgb = new float[3 * w * h];
        for (int i = 0; i < rgb.Length; i++) rgb[i] = random.NextSingle();
        var low = new AlphaMask(w, h);
        random.NextBytes(low.Data);
        var guide = new Frame(w * 2, h * 2);
        random.NextBytes(guide.Data);
        var output = new AlphaMask(guide.Width, guide.Height);
        up.Upsample(rgb, low, guide, output);
        return output.Data;
    }

    [Fact]
    public void Zooming_in_and_out_gives_the_same_mask_as_starting_fresh()
    {
        var kept = new GuidedUpsampler();
        foreach (var (w, h) in new[] { (512, 288), (192, 112), (384, 224), (512, 288), (256, 144) })
            Assert.Equal(Run(new GuidedUpsampler(), w, h, w), Run(kept, w, h, w));
    }
}