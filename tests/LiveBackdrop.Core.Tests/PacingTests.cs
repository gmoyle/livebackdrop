using System.Diagnostics;
using LiveBackdrop.Core.Pipeline;

namespace LiveBackdrop.Core.Tests;

public class PacingTests
{
    [Fact]
    public void Measures_how_evenly_frames_go_out()
    {
        var t = new FrameTiming(33.3);
        foreach (var at in new[] { 0, 33.3, 66.6, 99.9 }) t.Tick(at);
        Assert.True(t.Take().RmsMs < 0.01);
        // The 15.6 ms tick pattern: 31 / 47 ms gaps.
        t.Tick(131); t.Tick(178); t.Tick(209); t.Tick(256);
        var (rms, worst) = t.Take();
        Assert.InRange(rms, 9, 16);
        Assert.InRange(worst, 13, 15);
        Assert.Equal((0.0, 0.0), t.Take()); // reset
    }

    [Fact]
    public void Sleeps_close_to_the_time_asked()
    {
        using var s = new PreciseSleeper();
        if (OperatingSystem.IsWindows()) Assert.True(s.IsPrecise, "Windows 10 1803+ has high-resolution timers.");
        // A busy CI machine can delay any one wake-up, so take the best of three runs.
        double median = double.MaxValue;
        var sw = new Stopwatch();
        for (int attempt = 0; attempt < 3 && median >= 3; attempt++)
        {
            var errors = new List<double>();
            for (int i = 0; i < 30; i++)
            {
                sw.Restart();
                s.Sleep(7.5);
                errors.Add(sw.Elapsed.TotalMilliseconds - 7.5);
            }
            errors.Sort();
            median = Math.Min(median, errors[errors.Count / 2]);
        }
        Assert.True(median > -0.5, $"Woke early: median {median:0.00} ms.");
        // Thread.Sleep on Windows' default tick would be ~8 ms late here.
        if (s.IsPrecise) Assert.True(median < 3, $"Median oversleep {median:0.00} ms.");
    }
}
