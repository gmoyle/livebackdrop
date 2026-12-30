using System.Net;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

/// <summary>Pages that show several webcams: each is offered by name, and only the live ones.</summary>
public class PageCamerasTests
{
    private sealed class Web(params (string Address, string Type, string Text)[] pages) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var page = pages.FirstOrDefault(p => p.Address == request.RequestUri!.AbsoluteUri);
            return Task.FromResult(page.Address is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(Status) { Content = new StringContent(page.Text, System.Text.Encoding.UTF8, page.Type) });
        }
    }

    private static (string, string, string)[] Brownrice(string id, bool live = true) => new[]
    {
        ($"https://player.brownrice.com/embed/{id}", "text/html", $"<script src=\"https://live6.brownrice.com/?sn={id}&em=1\"></script>"),
        ($"https://live6.brownrice.com/?sn={id}&em=1", "text/javascript", $"src: \"https://live9.brownrice.com:444/{id}/{id}.stream/main_playlist.m3u8\""),
        ($"https://live9.brownrice.com:444/{id}/{id}.stream/main_playlist.m3u8", "application/vnd.apple.mpegurl",
            live ? "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=741080,CODECS=\"avc1.640029\",RESOLUTION=1920x1080\nchunk.m3u8" : "#EXTM3U\n#EXT-X-ENDLIST"),
        ($"https://live9.brownrice.com:444/{id}/{id}.stream/chunk.m3u8", "application/vnd.apple.mpegurl", "#EXTM3U\n#EXTINF:2,\na.ts"),
    };

    // As a webcam directory shows them: a still each, the player started by a script.
    private const string Directory = "https://cams.example.org/resort-cameras/heavenly/";
    private const string DirectoryHtml = """
        <script type="application/ld+json">{"@type":"ImageObject","url":"https:\/\/player.brownrice.com\/snapshot\/heavenlydipper"}</script>
        <div id="media"><img src="https://player.brownrice.com/snapshot/heavenlydipper" alt="Heavenly — Top of Dipper Cam preview"></div>
        <a data-id="heavenly/top-of-dipper"><img src="https://player.brownrice.com/snapshot/heavenlydipper" alt="Heavenly Top of Dipper Cam webcam preview" loading="lazy"></a>
        <a data-id="heavenly/gondola-midstation"><img src="https://player.brownrice.com/snapshot/heavenlymidstation" alt="Heavenly Gondola Midstation webcam preview"></a>
        <a data-id="heavenly/top-of-tram"><img src="https://player.brownrice.com/snapshot/heavenlytram" alt="Heavenly Top of Tram webcam preview"></a>
        <script type="module" src="/resort-cameras/app.js"></script>
        """;

    [Fact]
    public void A_directorys_stills_become_named_players()
    {
        var cams = PageCameras.Players(DirectoryHtml, new Uri(Directory));
        Assert.Equal(new[] { "Heavenly Top of Dipper Cam", "Heavenly Gondola Midstation", "Heavenly Top of Tram" }, cams.Select(c => c.Name));
        Assert.Equal("https://player.brownrice.com/embed/heavenlydipper", cams[0].Address);
        Assert.Equal("https://player.brownrice.com/snapshot/heavenlydipper", cams[0].Picture);
    }

    [Fact]
    public async Task Lists_only_the_cameras_that_are_live()
    {
        var web = new Web(new[] { (Directory, "text/html", DirectoryHtml) }
            .Concat(Brownrice("heavenlydipper")).Concat(Brownrice("heavenlymidstation", live: false)).Concat(Brownrice("heavenlytram")).ToArray());
        var scan = await PageCameras.ListAsync(Directory, CancellationToken.None, web);
        Assert.False(scan.Refused);
        Assert.Equal(new[] { "Heavenly Top of Dipper Cam", "Heavenly Top of Tram" }, scan.Cameras.Select(c => c.Name));
    }

    [Fact]
    public async Task A_resorts_page_of_players_is_named_from_its_headings()
    {
        const string page = "https://www.resort.example.com/mountain-cams";
        var html = """
            <h2>Live Mountain Cams</h2>
            <div class="cam"><h3>Top of Dipper Cam</h3><iframe src="https://player.brownrice.com/embed/heavenlydipper"></iframe></div>
            <div class="cam"><h3>East Peak</h3><iframe title="East Peak live" src="https://player.brownrice.com/embed/heavenlyeastpeak"></iframe></div>
            <iframe src="https://ads.example.net/container/1"></iframe>
            """;
        var web = new Web(new[] { (page, "text/html", html), ("https://ads.example.net/container/1", "text/html", "<p>ad</p>") }
            .Concat(Brownrice("heavenlydipper")).Concat(Brownrice("heavenlyeastpeak")).ToArray());
        var scan = await PageCameras.ListAsync(page, CancellationToken.None, web);
        Assert.Equal(new[] { "Top of Dipper Cam", "East Peak live" }, scan.Cameras.Select(c => c.Name));
        Assert.Equal("https://player.brownrice.com/snapshot/heavenlydipper", scan.Cameras[0].Picture);
    }

    [Fact]
    public async Task Says_when_a_site_turns_programs_away()
    {
        const string page = "https://www.resort.example.com/mountain-cams";
        var apology = new Web((page, "text/html", "<html><body>The system cannot process your request. We apologize for any inconvenience.</body></html>"));
        Assert.True((await PageCameras.ListAsync(page, CancellationToken.None, apology)).Refused);
        var forbidden = new Web((page, "text/html", "no")) { Status = HttpStatusCode.Forbidden };
        Assert.True((await PageCameras.ListAsync(page, CancellationToken.None, forbidden)).Refused);
        // A whole page that merely mentions a captcha isn't a refusal.
        Assert.False(PageCameras.LooksRefused("<script src='https://www.google.com/recaptcha/api.js'></script>" + new string('x', 40000)));
    }

    [Theory]
    [InlineData(4, 0, "This page has 4 live cameras. Choose one.")]
    [InlineData(4, 3, "This page has 4 live cameras, and you've added 3. Choose another.")]
    [InlineData(4, 4, "You've added all 4 cameras on this page.")]
    [InlineData(1, 1, "You've added the camera on this page.")]
    public void Says_how_many_are_added_already(int live, int added, string says) =>
        Assert.Equal(says, PageCameras.ChooseMessage(live, added));

    [Theory]
    [InlineData("http://192.168.1.50/")]
    [InlineData("http://me:secret@cams.example.org/")]
    [InlineData("rtsp://cams.example.org/live")]
    public async Task A_camera_at_home_or_with_a_sign_in_is_not_scanned(string address)
    {
        var web = new Web((address, "text/html", DirectoryHtml));
        Assert.Same(PageScan.None, await PageCameras.ListAsync(address, CancellationToken.None, web));
    }

    [Fact]
    public void A_page_cannot_list_a_player_at_home() =>
        Assert.Empty(PageCameras.Players("<iframe src='http://192.168.1.50/embed'></iframe><iframe src='https://cam.local/x'></iframe>", new Uri("http://cams.example.org/")));
}
