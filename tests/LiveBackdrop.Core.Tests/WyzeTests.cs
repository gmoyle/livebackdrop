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
              {"product_type":"Camera","product_model":"GW_GC1","mac":"GW_GC1_D03F27FE2A75","nickname":"OG","enr":"x","conn_state":1,"device_params":{"p2p_id":"GW_GC1_D03F27FE2A75","dtls":1}},
              {"product_type":"Camera","product_model":"GW_BE1","mac":"GW_BE1_AABBCCDDEEFF","nickname":"Door","conn_state":1,"device_params":{"dtls":1}},
              {"product_type":"Camera","product_model":"HL_CAM4","mac":"DD","nickname":"Fish","enr":"f","conn_state":0,"device_params":{"p2p_id":"Q","dtls":1}},
              {"product_type":"Camera","product_model":"WYZE_CAKP2JFUS","mac":"BB","nickname":"Attic","enr":"e","device_params":{"ip":"192.168.1.41","p2p_id":"P","dtls":0}},
              {"product_type":"Plug","product_model":"WLPP1","mac":"CC","nickname":"Lamp"}
            ]}}
            """;
        var cams = WyzeCloudClient.ParseCameras(json);
        Assert.Equal(new[] { "Attic", "Door", "Fish", "Garden", "OG" }, cams.Select(c => c.Nickname));

        var garden = cams.Single(c => c.Nickname == "Garden");
        Assert.True(garden.CanStreamLocally);
        Assert.True(garden.Online);
        Assert.Equal("wyze://192.168.1.40?uid=ABCDEFGHIJKLMNOPQRST&enr=k3y%2F%2B%3D&mac=D03F27AABBCC&model=HL_CAM4&dtls=true", garden.StreamUrl);
        Assert.DoesNotContain("enr=", garden.StreamUrlWithoutKey);

        // Cam OG: Gwell, streamed over the home network by gwell-proxy.
        var og = cams.Single(c => c.Nickname == "OG");
        Assert.False(og.CanStreamLocally);
        Assert.True(og.CanStreamGwell);
        Assert.True(og.CanAdd);
        Assert.Null(og.WhyNotSupported);
        Assert.Equal("gwell://GW_GC1_D03F27FE2A75?mac=GW_GC1_D03F27FE2A75&model=GW_GC1", og.SavedAddress);
        Assert.Equal("GW_GC1_D03F27FE2A75", WyzeStreamUrl.Mac(og.SavedAddress));
        Assert.True(garden.CanAdd);
        Assert.Equal(garden.StreamUrlWithoutKey, garden.SavedAddress);
        // Doorbell Pro: Gwell, but only through Wyze's cloud.
        Assert.Contains("cloud", cams.Single(c => c.Nickname == "Door").WhyNotSupported);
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

    [Theory]
    [InlineData("10.0.0.77", "wyze://10.0.0.77?")] // the router gave it a new address
    [InlineData(null, "wyze://10.0.0.5?")]         // not found: try the saved one
    public async Task Wyze_camera_is_reached_at_its_current_address(string? found, string expected)
    {
        var relay = new FakeRelay();
        string? asked = null;
        var factory = new FfmpegFrameSourceFactory("/nonexistent/ffmpeg", PlainTextSecretProtector.Instance, relay,
            findIp: (mac, _) => { asked = mac; return Task.FromResult(found); });
        var cam = new CameraDefinition
        {
            Kind = CameraKind.Wyze, Name = "Pet",
            Address = WyzeStreamUrl.Build("10.0.0.5", "UID", null, "2CAA8E000001", "WYZE_CAKP2JFUS", true),
            ProtectedPassword = "s3cret",
        };
        using var src = factory.Create(cam, new DecodeTarget(64, 36, 10));
        await Assert.ThrowsAsync<FrameSourceException>(() => src.RunAsync(_ => { }, CancellationToken.None)); // fake ffmpeg path
        Assert.Equal("2c:aa:8e:00:00:01", asked);
        Assert.StartsWith(expected, relay.Source);
        Assert.Contains("enr=s3cret", relay.Source);
        Assert.Contains("uid=UID", relay.Source);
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

    [Fact]
    public void Gwell_addresses_carry_the_device_id_and_an_optional_pinned_ip()
    {
        var url = GwellStreamUrl.Build("GW_WC_80482CBE98BC", "GW_WC", "192.168.0.182");
        Assert.True(GwellStreamUrl.IsGwell(url));
        Assert.False(GwellStreamUrl.IsGwell("wyze://1.2.3.4?mac=X"));
        Assert.Equal("GW_WC_80482CBE98BC", WyzeStreamUrl.Mac(url));
        Assert.Equal("192.168.0.182", GwellStreamUrl.Ip(url));
        Assert.Null(GwellStreamUrl.Ip(GwellStreamUrl.Build("GW_WC_80482CBE98BC", "GW_WC")));
        Assert.Equal("80:48:2c:be:98:bc", GwellStreamUrl.HardwareMac("GW_WC_80482CBE98BC"));
        Assert.Null(GwellStreamUrl.HardwareMac("GW_WC_NOTHEX123456"));
        Assert.Null(GwellStreamUrl.HardwareMac("AA"));
    }

    [Fact]
    public void Mars_request_is_signed_like_the_wyze_app()
    {
        var body = WyzeCloudClient.MarsBody("1700000000000", "abcdef0123456789");
        Assert.Equal("""{"nonce":"1700000000000","ttl_minutes":10080,"unique_id":"abcdef0123456789"}""", System.Text.Encoding.UTF8.GetString(body));
        // Same inputs through docker-wyze-bridge's marsSignBody (Go), worked out independently.
        Assert.Equal(MarsSignatureReference, WyzeCloudClient.MarsSignature("tok123", body));
    }

    // python3: hmac.new(md5(b"tok123wyze_app_secret_key_132").hexdigest().encode(), body, "md5").hexdigest()
    private const string MarsSignatureReference = "4e002019e8a2b1ec7bead9e9412af26d";

    [Fact]
    public void Mars_reply_gives_a_credential_or_a_readable_error()
    {
        var ok = WyzeCloudClient.ParseGwellCredential("""{"code":1,"msg":"","data":{"accessId":"123456","accessToken":"ab"}}""");
        Assert.Equal(new GwellCredential("123456", "ab"), ok);
        Assert.Throws<WyzeException>(() => WyzeCloudClient.ParseGwellCredential("""{"code":2001,"msg":"AccessTokenError"}"""));
        Assert.Throws<WyzeException>(() => WyzeCloudClient.ParseGwellCredential("""{"code":1,"data":{}}"""));
        Assert.Throws<WyzeException>(() => WyzeCloudClient.ParseGwellCredential("<html>", 502));
    }

    [Fact]
    public void Arp_tables_from_macos_and_windows()
    {
        const string mac = """
            ? (192.168.0.1) at 0:11:32:a:b:c on en0 ifscope [ethernet]
            ? (192.168.0.182) at 80:48:2c:be:98:bc on en0 ifscope [ethernet]
            ? (192.168.0.255) at ff:ff:ff:ff:ff:ff on en0 ifscope [ethernet]
            ? (192.168.0.77) at (incomplete) on en0 ifscope [ethernet]
            ? (224.0.0.251) at 1:0:5e:0:0:fb on en0 ifscope permanent [ethernet]
            """;
        var m = LanAddressFinder.ParseArpTable(mac);
        Assert.Equal("192.168.0.182", m["80:48:2c:be:98:bc"]);
        Assert.Equal("192.168.0.1", m["00:11:32:0a:0b:0c"]);
        Assert.Equal(2, m.Count);

        const string win = """

            Interface: 192.168.0.180 --- 0x7
              Internet Address      Physical Address      Type
              192.168.0.1           00-11-32-0a-0b-0c     dynamic
              192.168.0.182         80-48-2C-BE-98-BC     dynamic
              192.168.0.255         ff-ff-ff-ff-ff-ff     static
            """;
        var w = LanAddressFinder.ParseArpTable(win);
        Assert.Equal("192.168.0.182", w["80:48:2c:be:98:bc"]);
        Assert.Equal(2, w.Count);

        Assert.Equal("80:48:2c:be:98:bc", LanAddressFinder.NormalizeMac("80482CBE98BC"));
        Assert.Null(LanAddressFinder.NormalizeMac("not a mac"));
    }

    [Fact]
    public async Task Address_finder_reads_the_table_without_sweeping_when_it_can()
    {
        int reads = 0;
        var finder = new LanAddressFinder(readTable: _ => { reads++; return Task.FromResult("? (10.0.0.9) at 80:48:2c:be:98:bc on en0"); });
        Assert.Equal("10.0.0.9", await finder.FindAsync("80482CBE98BC"));
        Assert.Equal(1, reads);
    }

    [Theory]
    [InlineData("[GW_WC_1] session lasted 31s (streamed=false), next attempt in 4s", true)]
    [InlineData("[GW_WC_1] Stream error: deadman timeout: no stream data for 30s", true)]
    [InlineData("[KCP] input 1024 bytes", false)]
    public void Gwell_log_keeps_the_lines_that_explain_a_connection(string line, bool kept) => Assert.Equal(kept, GwellHost.IsTelling(line));

    [Fact]
    public async Task Gwell_shim_answers_gwell_proxy()
    {
        int mints = 0;
        using var host = new GwellHost("/nonexistent/gwell-proxy",
            (id, _) => { mints++; return Task.FromResult(new GwellCredential("42", "tok-" + id)); },
            findIp: (_, _) => Task.FromResult<string?>("192.168.0.182"));
        // Registering needs the process; drive the shim directly instead.
        await Assert.ThrowsAnyAsync<Exception>(() => host.PrepareAsync("fish", GwellStreamUrl.Build("GW_WC_80482CBE98BC", "GW_WC"), default));
        var secret = host.ShimUrl.Split('/').Last();

        var (s1, list) = await host.HandleAsync($"/{secret}/Camera/CameraList", default);
        Assert.Equal(200, s1);
        Assert.Equal("""["GW_WC_80482CBE98BC"]""", list);

        var (s2, info) = await host.HandleAsync($"/{secret}/Camera/DeviceInfo?deviceId=gw_wc_80482cbe98bc", default);
        Assert.Equal(200, s2);
        Assert.Contains("\"lanIp\":\"192.168.0.182\"", info);

        var (s3, token) = await host.HandleAsync($"/{secret}/Camera/CameraToken?deviceId=GW_WC_80482CBE98BC", default);
        Assert.Equal(200, s3);
        Assert.Contains("tok-GW_WC_80482CBE98BC", token);
        await host.HandleAsync($"/{secret}/Camera/CameraToken?deviceId=GW_WC_80482CBE98BC", default);
        Assert.Equal(1, mints); // reused, not minted again

        Assert.Equal(404, (await host.HandleAsync("/wrong/Camera/CameraList", default)).Status);
        Assert.Equal(404, (await host.HandleAsync($"/{secret}/Camera/DeviceInfo?deviceId=GW_WC_000000000000", default)).Status);
        Assert.Equal(400, (await host.HandleAsync($"/{secret}/Camera/CameraToken", default)).Status);
    }

    [Fact]
    public void First_frame_wait_defaults_to_twice_the_stall_time_and_can_be_longer()
    {
        var p = new ReconnectPolicy(StallTimeout: TimeSpan.FromSeconds(6));
        Assert.Equal(TimeSpan.FromSeconds(12), p.FirstFrame);
        Assert.Equal(TimeSpan.FromSeconds(60), (p with { FirstFrameTimeout = TimeSpan.FromSeconds(60) }).FirstFrame);
    }
}
