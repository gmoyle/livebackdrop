using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class SourceProblemsTests
{
    [Theory]
    [InlineData("Wyze streaming isn't available: go2rtc wasn't found next to LiveBackdrop.", "Part of LiveBackdrop that streams Wyze cameras is missing")]
    [InlineData("[rtsp @ 0x1234] method DESCRIBE failed: 401 Unauthorized", "turned down the user name or password")]
    [InlineData("[rtsp @ 0x1234] method DESCRIBE failed: 404 Not Found", "has no stream at that address")]
    [InlineData("rtsp://192.0.2.1/stream: Connection refused", "refused the connection")]
    [InlineData("[tcp @ 0x99] Connection to tcp://192.0.2.1:554 failed: No route to host", "can't be reached")]
    [InlineData("Timed out waiting for the first frame.", "didn't answer in time")]
    [InlineData("Stream stalled (no frames).", "picture stopped coming")]
    [InlineData("/Users/x/Beach.jpg: No such file or directory", "isn't there any more")]
    [InlineData("rtsp://x: Invalid data found when processing input", "doesn't give a video")]
    public void Known_causes_get_plain_words(string raw, string expected) =>
        Assert.Contains(expected, SourceProblems.Explain(raw));

    [Fact]
    public void Plain_messages_pass_through_and_log_lines_point_at_the_log()
    {
        Assert.Equal("This Wyze camera's key is missing. Refresh it from your Wyze account.",
            SourceProblems.Explain("This Wyze camera's key is missing. Refresh it from your Wyze account."));
        Assert.Equal("The stream stopped. The details are in the log (Options › Open log folder).",
            SourceProblems.Explain("[h264 @ 0x7f] error while decoding MB 12 4", "Options › Open log folder"));
        Assert.Null(SourceProblems.Explain(null));
        Assert.Null(SourceProblems.Explain("  "));
    }
}
