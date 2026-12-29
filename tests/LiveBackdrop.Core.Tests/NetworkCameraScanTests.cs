using System.Net;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Discovery;

namespace LiveBackdrop.Core.Tests;

public class NetworkCameraScanTests
{
    [Fact]
    public async Task Finds_video_on_a_web_page_and_a_camera_port_but_not_other_devices()
    {
        using var camera = new FakeCamera(("/", "text/html", "<img src='/cam/live'>"), ("/cam/live", "multipart/x-mixed-replace;boundary=f", "x"));
        using var printer = new FakeCamera(("/", "text/html", "<h1>Printer</h1>"));
        using var rtsp = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        rtsp.Start();
        int Port(FakeCamera c) => new Uri(c.Address).Port;
        int rtspPort = ((IPEndPoint)rtsp.LocalEndpoint).Port;
        var here = new[] { IPAddress.Loopback };
        var patient = TimeSpan.FromSeconds(10); // a busy test machine can miss the usual 0.7 s

        var found = Assert.Single(await NetworkCameraScan.ScanAsync(here, new[] { Port(printer), Port(camera) }, Array.Empty<int>(), CancellationToken.None, patient));
        Assert.Equal(CameraKind.Http, found.ToDefinition().Kind);
        Assert.Equal($"http://127.0.0.1:{Port(camera)}", found.ToDefinition().Address);
        Assert.False(found.NeedsAddress);

        Assert.Empty(await NetworkCameraScan.ScanAsync(here, new[] { Port(printer) }, Array.Empty<int>(), CancellationToken.None, patient));

        var bare = Assert.Single(await NetworkCameraScan.ScanAsync(here, Array.Empty<int>(), new[] { rtspPort }, CancellationToken.None, patient));
        Assert.True(bare.NeedsAddress);
        Assert.Equal($"127.0.0.1:{rtspPort}", bare.Host);
    }

    [Theory]
    [InlineData("192.168.0.5", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("169.254.1.1", false)]
    public void Only_private_networks_are_searched(string address, bool expected) => Assert.Equal(expected, NetworkCameraScan.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public void Searches_only_the_addresses_next_door()
    {
        var around = NetworkCameraScan.Around(IPAddress.Parse("10.1.2.3")).ToList();
        Assert.Equal(254, around.Count);
        Assert.All(around, a => Assert.StartsWith("10.1.2.", a.ToString()));
    }
}
