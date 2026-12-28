using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class HlsVariantsTests
{
    private const string Master = """
        #EXTM3U
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=2149280,CODECS="mp4a.40.2,avc1.64001f",RESOLUTION=1280x720,NAME="720"
        url_0/193039199_mp4_h264_aac_hd_7.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=246440,CODECS="mp4a.40.5,avc1.42000d",RESOLUTION=320x184,NAME="240"
        url_2/193039199_mp4_h264_aac_ld_7.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=460560,CODECS="mp4a.40.5,avc1.420016",RESOLUTION=512x288,NAME="380"
        url_4/193039199_mp4_h264_aac_7.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=836280,CODECS="mp4a.40.2,avc1.64001f",RESOLUTION=848x480,NAME="480"
        url_6/193039199_mp4_h264_aac_hq_7.m3u8
        #EXT-X-STREAM-INF:PROGRAM-ID=1,BANDWIDTH=6221600,CODECS="mp4a.40.2,avc1.640028",RESOLUTION=1920x1080,NAME="1080"
        url_8/193039199_mp4_h264_aac_fhd_7.m3u8
        """;

    private static readonly Uri MasterAddress = new("https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8");

    [Fact]
    public void Reads_every_level_with_an_absolute_address()
    {
        var levels = HlsVariants.Parse(Master, MasterAddress);
        Assert.Equal(5, levels.Count);
        Assert.Equal("https://test-streams.mux.dev/x36xhzz/url_0/193039199_mp4_h264_aac_hd_7.m3u8", levels[0].Address.ToString());
        Assert.Equal((1280, 720, 2149280L), (levels[0].Width, levels[0].Height, levels[0].Bandwidth));
    }

    [Theory]
    [InlineData(720, 720)]    // the output size exactly
    [InlineData(480, 480)]    // the smallest level at least as tall
    [InlineData(500, 720)]    // 480 is too short, so 720
    [InlineData(2160, 1080)]  // nothing that tall: the tallest
    public void Picks_the_smallest_level_at_least_the_output_height(int target, int expected)
    {
        var pick = HlsVariants.Pick(HlsVariants.Parse(Master, MasterAddress), target);
        Assert.Equal(expected, pick!.Height);
    }

    [Fact]
    public void A_media_playlist_or_other_address_is_left_alone()
    {
        Assert.Empty(HlsVariants.Parse("#EXTM3U\n#EXTINF:10,\nsegment0.ts\n", MasterAddress));
        Assert.Null(HlsVariants.Pick(Array.Empty<HlsVariants.Variant>(), 720));
        Assert.False(HlsVariants.LooksLikeHls("rtsp://192.0.2.1/stream", out _));
        Assert.False(HlsVariants.LooksLikeHls("https://example.com/video.mp4", out _));
        Assert.True(HlsVariants.LooksLikeHls("https://example.com/live/index.m3u8?token=1", out _));
    }

    [Fact]
    public void Levels_without_a_resolution_go_by_bandwidth()
    {
        const string noSizes = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=3000000\nhigh.m3u8\n";
        Assert.EndsWith("high.m3u8", HlsVariants.Pick(HlsVariants.Parse(noSizes, MasterAddress), 720)!.Address.ToString());
    }
}
