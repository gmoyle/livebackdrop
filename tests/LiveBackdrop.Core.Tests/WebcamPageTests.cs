using System.Net;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

/// <summary>Public webcam pages, whose player and video are on other hosts than the page.</summary>
public class WebcamPageTests
{
    private const string Page = "https://player.example.com/embed/tram", Script = "https://live9.example.com/?sn=tram", Video = "https://live9.example.com:444/tram/main.m3u8";

    private sealed class Web(params (string Address, string Type, string Text)[] pages) : HttpMessageHandler
    {
        public List<string> Asked { get; } = new();
        public List<string> Agents { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var address = request.RequestUri!.AbsoluteUri;
            lock (Asked) { Asked.Add(address); Agents.Add(request.Headers.UserAgent.ToString()); }
            var page = pages.FirstOrDefault(p => p.Address == address);
            return Task.FromResult(page.Address is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page.Text, System.Text.Encoding.UTF8, page.Type) });
        }
    }

    private static Task<string?> Find(Web web, string address = Page) => StreamFinder.FindAsync(address, CancellationToken.None, web);

    [Fact]
    public async Task Follows_the_players_script_to_its_playlist()
    {
        var web = new Web((Page, "text/html", $"<script src='https://cdn.example.net/video.js'></script><script id='a' src=\"{Script}\"></script>"),
            (Script, "text/javascript", $"cam['playlistUrl'] = \"{Video}\";"), (Video, "application/vnd.apple.mpegurl", "#EXTM3U"));
        Assert.Equal(Video, await Find(web));
        Assert.DoesNotContain("https://cdn.example.net/video.js", web.Asked);
    }

    [Fact]
    public async Task Follows_a_frame_and_an_address_written_as_json()
    {
        var web = new Web(("https://resort.example.org/cams", "text/html", $"<iframe width=1 src='{Page}'></iframe>"),
            (Page, "text/html", "<script>setup({\"file\":\"https:\\/\\/live9.example.com:444\\/tram\\/main.m3u8\"})</script>"), (Video, "application/octet-stream", "#EXTM3U"));
        Assert.Equal(Video, await Find(web, "https://resort.example.org/cams"));
    }

    [Theory]
    [InlineData("http://192.168.1.50/")]
    [InlineData("http://camera.local/")]
    [InlineData("http://me:secret@cam.example.com/")]
    public async Task A_home_camera_or_one_with_a_sign_in_never_leads_elsewhere(string address)
    {
        var web = new Web((address.Replace("me:secret@", ""), "text/html", $"<iframe src='{Page}'></iframe> '{Video}'"), (address, "text/html", $"<iframe src='{Page}'></iframe> '{Video}'"),
            (Video, "application/vnd.apple.mpegurl", "#EXTM3U"));
        Assert.Null(await Find(web, address));
        Assert.NotEmpty(web.Asked);
        Assert.All(web.Asked, a => Assert.Equal(new Uri(address).Host, new Uri(a).Host));
    }

    [Theory]
    [InlineData("https://192.168.1.1/a.m3u8")]
    [InlineData("https://127.0.0.1/a.m3u8")]
    [InlineData("https://[::1]/a.m3u8")]
    [InlineData("https://router.lan/a.m3u8")]
    [InlineData("https://nas/a.m3u8")]
    [InlineData("http://live.example.com/a.m3u8")] // from https down to http
    [InlineData("https://manifest.googlevideo.com/a.m3u8")]
    public void A_public_page_cannot_point_into_the_home_network(string link) =>
        Assert.Empty(StreamFinder.PlayerLinks($"'{link}' <iframe src='{link}'></iframe>", new Uri(Page)).Playlists);

    [Fact]
    public async Task A_decorative_clip_on_a_public_page_is_not_the_webcam()
    {
        const string page = "https://resort.example.org/cams", clip = "https://resort.example.org/uploads/Snowshoeing.mp4", stream = "https://resort.example.org/video/clip";
        var decor = new Web((page, "text/html", $"<video src='{clip}'></video> '{stream}'"), (clip, "video/mp4", "x"), (stream, "video/mp4", "x"));
        Assert.Null(await Find(decor, page));
        Assert.All(decor.Agents, a => Assert.Equal(WebAgent.Name, a));
        var both = new Web((page, "text/html", $"<video src='{clip}'></video> '{Video}'"), (clip, "video/mp4", "x"), (Video, "application/vnd.apple.mpegurl", "#EXTM3U"));
        Assert.Equal(Video, await Find(both, page));
        // A camera at home may well serve a file.
        const string home = "http://192.168.1.50/", file = "http://192.168.1.50/video/now.mp4";
        Assert.Equal(file, await Find(new Web((home, "text/html", $"<video src='{file}'></video>"), (file, "video/mp4", "x")), home));
    }

    [Fact]
    public async Task Skips_a_radio_station_and_a_recording_for_the_live_picture()
    {
        const string radio = "https://live9.example.com/mood/playlist.m3u8", lapse = "https://live9.example.com/lapse/playlist.m3u8", day = "https://live9.example.com/lapse/day.m3u8";
        var web = new Web((Page, "text/html", $"'{radio}' '{lapse}' '{Video}'"),
            (radio, "application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=128000,CODECS=\"mp4a.40.2\"\nchunks.m3u8"),
            (lapse, "application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900000,RESOLUTION=1280x720\nday.m3u8"),
            (day, "application/vnd.apple.mpegurl", "#EXTM3U\n#EXTINF:10,\na.ts\n#EXT-X-ENDLIST"),
            (Video, "application/vnd.apple.mpegurl", "#EXTM3U"));
        Assert.Equal(Video, await Find(web));
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXTINF:9.6,\nmedia_1.ts", true)]
    [InlineData("#EXTM3U\n#EXTINF:9.6,\nmedia_1.aac?x=1", false)]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=47117,CODECS=\"avc1.64001f\"\na.m3u8", true)]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=47117\na.m3u8", true)]
    public void Tells_live_pictures_from_sound(string playlist, bool live) => Assert.Equal(live, StreamFinder.IsLiveVideo(playlist));

    [Fact]
    public async Task A_playlist_cannot_lead_into_the_home_network()
    {
        var web = new Web((Page, "text/html", $"'{Video}'"),
            (Video, "application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1,RESOLUTION=640x360\nhttp://192.168.1.1/a.m3u8"));
        Assert.Null(await Find(web));
        Assert.DoesNotContain(web.Asked, a => a.Contains("192.168"));
    }

    [Fact]
    public void Says_its_own_name_and_never_asks_for_a_page_without_end()
    {
        Assert.Matches(@"^LiveBackdrop/\d+\.\d+\.\d+$", WebAgent.Name);
        var cam = new Config.CameraDefinition { Kind = Config.CameraKind.Http, Address = Page };
        var args = FfmpegArguments.ForStream(cam, Page, new DecodeTarget(1280, 720, 30));
        Assert.Equal(WebAgent.Name, args[args.IndexOf("-user_agent") + 1]);
        Assert.DoesNotContain("-reconnect_streamed", args);
    }

    [Fact]
    public async Task Pages_that_lead_in_circles_end()
    {
        var many = string.Concat(Enumerable.Range(0, 50).Select(i => $"<iframe src='https://f{i}.example.com/'></iframe>"));
        var web = new Web(Enumerable.Range(0, 50).Select(i => ($"https://f{i}.example.com/", "text/html", many)).Append((Page, "text/html", many)).ToArray());
        Assert.Null(await Find(web));
        Assert.True(web.Asked.Count(a => new Uri(a).Host.StartsWith('f')) <= 6);
    }
}

/// <summary>Public video servers that turn away a share of new viewers at random (Caltrans' traffic cameras).</summary>
public class RefusingServerTests
{
    private const string Page = "https://cwwp.example.gov/vm/loc/cam.htm", Video = "https://media.example.gov/cam.stream/playlist.m3u8";

    /// <summary>Says "403 Forbidden" to the first <paramref name="refusals"/> asks for each address.</summary>
    private sealed class Moody(int refusals, params (string Address, string Type, string Text)[] pages) : HttpMessageHandler
    {
        private readonly Dictionary<string, int> _asked = new();
        public int Asked(string address) { lock (_asked) return _asked.GetValueOrDefault(address); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var address = request.RequestUri!.AbsoluteUri;
            int n;
            lock (_asked) n = _asked[address] = _asked.GetValueOrDefault(address) + 1;
            var page = pages.FirstOrDefault(p => p.Address == address);
            if (page.Address is null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (n <= refusals && page.Type != "text/html") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page.Text, System.Text.Encoding.UTF8, page.Type) });
        }
    }

    private static (string, string, string)[] Site(string page = Page, string video = Video) => new[]
    {
        (page, "text/html", $"<video id='my-video'><source src='{video}' type='application/x-mpegURL'></video>"),
        (video, "application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=2136582,CODECS=\"avc1.66.30\",RESOLUTION=640x480\nchunklist.m3u8"),
        (video.Replace("playlist.m3u8", "chunklist.m3u8"), "application/vnd.apple.mpegurl", "#EXTM3U\n#EXTINF:10.0,\nmedia_1.ts"),
    };

    [Fact]
    public async Task A_public_server_that_refuses_at_first_is_asked_again()
    {
        var web = new Moody(2, Site());
        Assert.Equal(Video, await StreamFinder.FindAsync(Page, CancellationToken.None, web));
        Assert.True(web.Asked(Video) >= 3);
    }

    [Fact]
    public async Task One_that_always_refuses_is_given_up_on()
    {
        var web = new Moody(100, Site());
        Assert.Null(await StreamFinder.FindAsync(Page, CancellationToken.None, web, openOnly: true));
        Assert.True(web.Asked(Video) <= FfmpegFrameSource.RefusalTries * 2); // a few times, not forever
    }

    [Fact]
    public async Task A_camera_at_home_that_says_forbidden_is_asked_once()
    {
        const string home = "http://192.168.1.50/", video = "http://192.168.1.50/live/playlist.m3u8";
        var web = new Moody(100, Site(home, video));
        await StreamFinder.FindAsync(home, CancellationToken.None, web, openOnly: true);
        Assert.Equal(1, web.Asked(video));
    }
}
