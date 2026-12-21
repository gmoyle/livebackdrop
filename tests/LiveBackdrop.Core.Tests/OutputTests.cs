using LiveBackdrop.Core.Output;

namespace LiveBackdrop.Core.Tests;

public class OutputTests
{
    [Fact]
    public void Queue_layout_matches_the_driver_and_obs_shared_memory_queue()
    {
        var l = new FrameQueueLayout(1280, 720, 30);
        int frame = 1280 * 720 * 3 / 2;
        Assert.Equal(96, l.SlotOffsets[0]);                                       // 80-byte header aligned to 32
        Assert.Equal(FrameQueueLayout.Align(96 + frame + 32), l.SlotOffsets[1]);
        Assert.Equal(FrameQueueLayout.Align(l.SlotOffsets[1] + frame + 32), l.SlotOffsets[2]);
        Assert.Equal(FrameQueueLayout.Align(l.SlotOffsets[2] + frame + 32), l.TotalSize);
        Assert.Equal(333_333UL, l.Interval);                                       // 100 ns units
        Assert.All(l.SlotOffsets, o => Assert.Equal(0, o % 32));
    }
}
