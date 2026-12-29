using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class StreamAddressTests
{
    [Theory]
    [InlineData("https://www.liveplayer.org/?url=https%3A%2F%2Fdemo.unified-streaming.com%2Fk8s%2Flive%2Fstable%2Flive.isml%2F.m3u8",
                "https://demo.unified-streaming.com/k8s/live/stable/live.isml/.m3u8")]
    [InlineData("https://player.example/play?autoplay=1&src=rtsp%3A%2F%2F192.168.1.5%2Fstream1", "rtsp://192.168.1.5/stream1")]
    [InlineData("  https://cdn.example/live/index.m3u8?token=abc  ", "https://cdn.example/live/index.m3u8?token=abc")]
    [InlineData("https://cam.example/video.mjpg?resolution=720", "https://cam.example/video.mjpg?resolution=720")]
    [InlineData("https://example.com/page?q=hello", "https://example.com/page?q=hello")]
    [InlineData("rtsp://user@10.0.0.2:554/live", "rtsp://user@10.0.0.2:554/live")]
    [InlineData("/Users/me/video.mp4", "/Users/me/video.mp4")]
    public void Unwraps_player_links_and_leaves_streams_alone(string pasted, string expected) =>
        Assert.Equal(expected, StreamAddress.Unwrap(pasted));

    [Theory]
    [InlineData(" 192.168.1.50 ", "http://192.168.1.50")]
    [InlineData("192.168.1.50:81/stream", "http://192.168.1.50:81/stream")]
    [InlineData("camera.local/live", "http://camera.local/live")]
    [InlineData("http://192.168.1.50", "http://192.168.1.50")]
    [InlineData("rtsp://192.168.1.50/live", "rtsp://192.168.1.50/live")]
    [InlineData("5", "5")]
    [InlineData("my camera", "my camera")]
    [InlineData("C:\\Videos\\garden.mp4", "C:\\Videos\\garden.mp4")]
    [InlineData("", "")]
    public void Adds_http_to_an_address_typed_without_it(string typed, string expected) =>
        Assert.Equal(expected, StreamAddress.FromUser(typed));
}
