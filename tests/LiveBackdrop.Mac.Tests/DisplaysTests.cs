using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac.Tests;

/// <summary>Startup waits for an awake display instead of quitting (Avalonia can't start without one).</summary>
public sealed class DisplaysTests
{
    private sealed class Lines : ILogger
    {
        public readonly List<string> All = new();
        public void Log(LogLevel level, string message) => All.Add(message);
    }

    [Fact]
    public void Starts_straight_away_when_a_display_is_awake()
    {
        var log = new Lines();
        int slept = 0;
        Displays.WaitUntilAwake(log, awake: () => 1, sleep: _ => slept++);
        Assert.Equal(0, slept);
        Assert.Empty(log.All);
    }

    [Fact]
    public void Waits_while_the_display_is_asleep_then_starts()
    {
        var log = new Lines();
        var counts = new Queue<int>(new[] { 0, 0, 0, 1 });
        int slept = 0;
        Displays.WaitUntilAwake(log, awake: counts.Dequeue, every: TimeSpan.FromSeconds(2), sleep: _ => slept++);
        Assert.Equal(3, slept);
        Assert.Empty(counts);
        Assert.Contains(log.All, l => l.Contains("asleep"));
        Assert.Contains(log.All, l => l.Contains("woke after 6 s"));
    }

    [Fact]
    public void Counts_this_macs_displays_without_failing()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Assert.True(Displays.Awake() >= 0);
    }
}
