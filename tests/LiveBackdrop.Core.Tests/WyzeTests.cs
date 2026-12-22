using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Core.Wyze;

namespace LiveBackdrop.Core.Tests;

public class WyzeTests
{
    [Fact]
    public void Password_is_triple_md5_unless_prehashed()
    {
        Assert.Equal(32, WyzeCloudClient.HashPassword("password").Length);
        Assert.Equal(Md5x3("hunter2"), WyzeCloudClient.HashPassword("  hunter2 "));
        Assert.Equal("abc123", WyzeCloudClient.HashPassword("MD5:abc123"));
    }

    private static string Md5x3(string s)
    {
        for (int i = 0; i < 3; i++)
            s = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        return s;
    }

    [Fact]
    public void Login_success_mfa_and_errors()
    {
        var ok = WyzeCloudClient.ParseLogin("""{"access_token":"tok","refresh_token":"r","user_id":"u1"}""");
        Assert.Equal("tok", ok.AccessToken);

        var mfa = Assert.Throws<WyzeMfaRequiredException>(() => WyzeCloudClient.ParseLogin("""{"mfa_options":["TotpVerificationCode"],"access_token":""}"""));
        Assert.Contains("TotpVerificationCode", mfa.Message);

        var bad = Assert.Throws<WyzeException>(() => WyzeCloudClient.ParseLogin("""{"errorCode":2000,"description":"UserIsLocked"}""", 400));
        Assert.Contains("email or password", bad.Message);

        Assert.Throws<WyzeException>(() => WyzeCloudClient.ParseLogin("<html>", 502));
    }

    [Fact]
    public void Parses_device_list_and_classifies_support()
    {
        const string json = """
            {"code":"1","msg":"","data":{"device_list":[
              {"product_type":"Camera","product_model":"HL_CAM4","mac":"D03F27AABBCC","nickname":"Garden","enr":"k3y/+=","firmware_ver":"4.52.9.5332","conn_state":1,
               "device_params":{"ip":"192.168.1.40","p2p_id":"ABCDEFGHIJKLMNOPQRST","dtls":1}},
              {"product_type":"Camera","product_model":"GW_GC1","mac":"AA","nickname":"OG","enr":"x","conn_state":1,"device_params":{"p2p_id":"","dtls":0}},
              {"product_type":"Camera","product_model":"HL_CAM4","mac":"DD","nickname":"Fish","enr":"f","conn_state":0,"device_params":{"p2p_id":"Q","dtls":1}},
              {"product_type":"Camera","product_model":"WYZE_CAKP2JFUS","mac":"BB","nickname":"Attic","enr":"e","device_params":{"ip":"192.168.1.41","p2p_id":"P","dtls":0}},
              {"product_type":"Plug","product_model":"WLPP1","mac":"CC","nickname":"Lamp"}
            ]}}
            """;
        var cams = WyzeCloudClient.ParseCameras(json);
        Assert.Equal(new[] { "Attic", "Fish", "Garden", "OG" }, cams.Select(c => c.Nickname));

        var garden = cams.Single(c => c.Nickname == "Garden");
        Assert.True(garden.CanStreamLocally);
        Assert.True(garden.Online);
        Assert.Equal("wyze://192.168.1.40?uid=ABCDEFGHIJKLMNOPQRST&enr=k3y%2F%2B%3D&mac=D03F27AABBCC&model=HL_CAM4&dtls=true", garden.StreamUrl);
        Assert.DoesNotContain("enr=", garden.StreamUrlWithoutKey);

        Assert.Contains("Gwell", cams.Single(c => c.Nickname == "OG").WhyNotSupported);
        // Unplugged: no IP either, but it's offline, not unsupported.
        Assert.StartsWith("Offline", cams.Single(c => c.Nickname == "Fish").WhyNotSupported);
        Assert.Contains("firmware", cams.Single(c => c.Nickname == "Attic").WhyNotSupported);
    }

    [Fact]
    public void Device_list_error_is_reported() =>
        Assert.Throws<WyzeException>(() => WyzeCloudClient.ParseCameras("""{"code":"2001","msg":"AccessTokenError"}"""));

    [Fact]
    public void Key_is_reinserted_and_mac_extracted()
    {
        var stored = WyzeStreamUrl.Build("10.0.0.5", "UID", null, "MAC1", "HL_CAM4", true);
        var full = WyzeStreamUrl.WithKey(stored, "s3cret");
        Assert.Equal("wyze://10.0.0.5?uid=UID&enr=s3cret&mac=MAC1&model=HL_CAM4&dtls=true", full);
        Assert.Equal(full, WyzeStreamUrl.WithKey(full, "s3cret")); // idempotent
        Assert.Equal("MAC1", WyzeStreamUrl.Mac(full));
    }

    private sealed class FakeRelay : IStreamRelay
    {
        public string? Name, Source;
        public Task<string> PrepareAsync(string name, string source, CancellationToken ct)
        {
            Name = name; Source = source;
            return Task.FromResult("rtsp://127.0.0.1:1/" + name);
        }
    }

    [Fact]
    public async Task Wyze_camera_is_decoded_through_the_relay_with_its_key()
    {
        var relay = new FakeRelay();
        var factory = new FfmpegFrameSourceFactory("/nonexistent/ffmpeg", PlainTextSecretProtector.Instance, relay);
        var cam = new CameraDefinition
        {
            Kind = CameraKind.Wyze, Name = "Garden",
            Address = WyzeStreamUrl.Build("10.0.0.5", "UID", null, "D0:3F:27:AA", "HL_CAM4", true),
            ProtectedPassword = "s3cret",
        };
        using var src = factory.Create(cam, new DecodeTarget(64, 36, 10));
        await Assert.ThrowsAsync<FrameSourceException>(() => src.RunAsync(_ => { }, CancellationToken.None)); // fake ffmpeg path
        Assert.Equal("wyze_d03f27aa", relay.Name);
        Assert.Contains("enr=s3cret", relay.Source);
    }

    [Fact]
    public void Wyze_camera_without_relay_or_key_fails_clearly()
    {
        var cam = new CameraDefinition { Kind = CameraKind.Wyze, Address = "wyze://1.2.3.4?uid=U&mac=M&model=X&dtls=true", ProtectedPassword = "k" };
        var noRelay = new FfmpegFrameSourceFactory("ffmpeg", PlainTextSecretProtector.Instance);
        Assert.Contains("go2rtc", Assert.Throws<FrameSourceException>(() => noRelay.Create(cam, new DecodeTarget(64, 36, 10))).Message);
        cam.ProtectedPassword = null;
        var withRelay = new FfmpegFrameSourceFactory("ffmpeg", PlainTextSecretProtector.Instance, new FakeRelay());
        Assert.Contains("key", Assert.Throws<FrameSourceException>(() => withRelay.Create(cam, new DecodeTarget(64, 36, 10))).Message);
    }

    [Fact]
    public void Go2rtc_config_binds_to_loopback_only()
    {
        var cfg = Go2RtcHost.BuildConfig(41984, 48554);
        Assert.Contains("listen: \"127.0.0.1:41984\"", cfg);
        Assert.Contains("listen: \"127.0.0.1:48554\"", cfg);
        Assert.Contains("webrtc:\n  listen: \"\"", cfg.Replace("\r\n", "\n"));
    }
}
