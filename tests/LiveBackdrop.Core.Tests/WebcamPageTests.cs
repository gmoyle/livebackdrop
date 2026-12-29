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
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var address = request.RequestUri!.AbsoluteUri;
            lock (Asked) Asked.Add(address);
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
    public async Task Pages_that_lead_in_circles_end()
    {
        var many = string.Concat(Enumerable.Range(0, 50).Select(i => $"<iframe src='https://f{i}.example.com/'></iframe>"));
        var web = new Web(Enumerable.Range(0, 50).Select(i => ($"https://f{i}.example.com/", "text/html", many)).Append((Page, "text/html", many)).ToArray());
        Assert.Null(await Find(web));
        Assert.True(web.Asked.Count(a => new Uri(a).Host.StartsWith('f')) <= 6);
    }
}
