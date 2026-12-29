using System.Net;
using System.Net.Sockets;
using System.Text;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class StreamFinderTests
{
    private static readonly Uri Page = new("http://192.0.2.5/");

    private static string First(string html) => StreamFinder.Candidates(html, Page)[0].AbsoluteUri;

    [Theory]
    [InlineData("<script>v.src='http://'+location.hostname+':81/stream';</script>", "http://192.0.2.5:81/stream")]
    [InlineData("<script>v.src=`${location.protocol}//${location.hostname}:81/stream`;</script>", "http://192.0.2.5:81/stream")]
    [InlineData("<img src=\"/logo.png\"><img id=cam src=\"video_feed\">", "http://192.0.2.5/video_feed")]
    [InlineData("<img src='/webcam/?action=stream&amp;n=1'>", "http://192.0.2.5/webcam/?action=stream&n=1")]
    [InlineData("<video><source src='live/index.m3u8'></video>", "http://192.0.2.5/live/index.m3u8")]
    [InlineData("<script>var u = \"/cgi-bin/mjpeg\";</script>", "http://192.0.2.5/cgi-bin/mjpeg")]
    public void Finds_the_video_a_page_mentions(string html, string expected) => Assert.Equal(expected, First(html));

    [Theory]
    [InlineData("<img src='http://elsewhere.example/stream'>")]   // another host is never asked
    [InlineData("<script src='/stream.js'></script><link href='/video.css'><img src='/live.png'>")]
    [InlineData("<a href='/about'>About</a>")]
    [InlineData("")]
    public void Ignores_other_hosts_and_things_that_are_not_video(string html) => Assert.Empty(StreamFinder.Candidates(html, Page));

    [Fact]
    public void Keeps_the_sign_in_for_the_same_camera()
    {
        var found = StreamFinder.Candidates("<img src='/stream'>", new Uri("http://me:p%40ss@192.0.2.5/"));
        Assert.Equal("http://me:p%40ss@192.0.2.5/stream", found[0].AbsoluteUri);
    }

    [Fact]
    public void Never_goes_from_https_to_http() =>
        Assert.Empty(StreamFinder.Candidates("<img src='http://192.0.2.5/stream'>", new Uri("https://me:pass@192.0.2.5/")));

    [Theory]
    [InlineData("multipart/x-mixed-replace", true)]
    [InlineData("video/mp4", true)]
    [InlineData("application/vnd.apple.mpegurl", true)]
    [InlineData("image/jpeg", false)]
    [InlineData("text/html", false)]
    [InlineData(null, false)]
    public void Knows_video_from_its_content_type(string? type, bool video) => Assert.Equal(video, StreamFinder.IsVideo(type));

    [Fact]
    public async Task Finds_a_stream_the_page_links_to()
    {
        using var camera = new FakeCamera(("/", "text/html", "<img src='/snapshot'><img src='/cam/live'>"),
            ("/snapshot", "image/jpeg", "x"), ("/cam/live", "multipart/x-mixed-replace;boundary=frame", "x"));
        Assert.Equal(camera.Address + "cam/live", await StreamFinder.FindAsync(camera.Address, default));
    }

    [Fact]
    public async Task Tries_the_usual_places_when_the_page_does_not_say()
    {
        using var camera = new FakeCamera(("/", "text/html; charset=utf-8", "<h1>Camera</h1>"),
            ("/video_feed", "multipart/x-mixed-replace;boundary=frame", "x"));
        Assert.Equal(camera.Address + "video_feed", await StreamFinder.FindAsync(camera.Address, default));
    }

    [Fact]
    public async Task Gives_up_quietly_without_video_or_without_a_page()
    {
        using var noVideo = new FakeCamera(("/", "text/html", "<img src='/stream'>"), ("/stream", "text/html", "x"));
        Assert.Null(await StreamFinder.FindAsync(noVideo.Address, default));
        using var notAPage = new FakeCamera(("/", "application/json", "{}"), ("/stream", "video/mp4", "x"));
        Assert.Null(await StreamFinder.FindAsync(notAPage.Address, default));
        Assert.Null(await StreamFinder.FindAsync("rtsp://192.0.2.5/stream", default));
    }

    [Fact]
    public async Task Cancelling_stops_the_search()
    {
        using var camera = new FakeCamera(("/", "text/html", "x"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StreamFinder.FindAsync(camera.Address, cts.Token));
    }

    [Fact]
    public async Task Ffmpeg_source_plays_the_video_behind_a_web_page()
    {
        if (FfmpegLocator.Find() is not { } ffmpeg) return;
        var clip = Path.Combine(Path.GetTempPath(), $"lb-page-{Guid.NewGuid():N}.mjpeg");
        try
        {
            using (var make = System.Diagnostics.Process.Start(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=0x3366CC:s=320x240:r=10", "-frames:v", "20", "-f", "mpjpeg", clip })!)
                await make.WaitForExitAsync();
            using var camera = new FakeCamera(("/", "text/html", "<img src='/cam/live'>"),
                ("/cam/live", "multipart/x-mixed-replace;boundary=ffmpeg", Encoding.Latin1.GetString(await File.ReadAllBytesAsync(clip))));
            var cam = new Config.CameraDefinition { Kind = Config.CameraKind.Http, Address = camera.Address };
            using var src = new FfmpegFrameSource(ffmpeg, FfmpegArguments.ForStream(cam, cam.Address, new DecodeTarget(64, 48, 10)), 64, 48, "page");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            byte? blue = null;
            await src.RunAsync(f => { blue ??= f.Data[0]; cts.Cancel(); }, cts.Token);
            Assert.NotNull(blue);
            Assert.InRange((int)blue.Value, 0xCC - 12, 0xCC + 12);
        }
        finally { File.Delete(clip); }
    }

    /// <summary>A tiny web server on this computer. Anything it wasn't given is a 404.</summary>
    private sealed class FakeCamera : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public string Address { get; }

        public FakeCamera(params (string Path, string Type, string Body)[] pages)
        {
            _listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true) _ = AnswerAsync(await _listener.AcceptTcpClientAsync(), pages);
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
            });
        }

        private static async Task AnswerAsync(TcpClient client, (string Path, string Type, string Body)[] pages)
        {
            using var c = client;
            try
            {
                using var reader = new StreamReader(c.GetStream(), Encoding.ASCII, leaveOpen: true);
                var path = (await reader.ReadLineAsync())?.Split(' ')[1];
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                var page = pages.FirstOrDefault(p => p.Path == path);
                var reply = page.Path is null
                    ? "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : $"HTTP/1.1 200 OK\r\nContent-Type: {page.Type}\r\nContent-Length: {page.Body.Length}\r\nConnection: close\r\n\r\n{page.Body}";
                await c.GetStream().WriteAsync(Encoding.Latin1.GetBytes(reply));
            }
            catch (IOException) { }
        }

        public void Dispose() => _listener.Stop();
    }
}
