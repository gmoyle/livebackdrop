using System.Text;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class StreamSetupTests
{
    private static CameraDefinition Rtsp() => new() { Kind = CameraKind.Rtsp, Address = "rtsp://192.0.2.5/live" };
    private static Task<StreamSetup.Result> Connect(IFrameSourceFactory f, CameraDefinition c) => StreamSetup.ConnectAsync(f, c, "the log");

    [Fact]
    public async Task Works_first_time_with_nothing_to_ask()
    {
        var f = new Scripted(_ => null);
        var r = await Connect(f, Rtsp());
        Assert.Equal(StreamSetup.Outcome.Works, r.Outcome);
        Assert.NotNull(r.Picture);
        Assert.Equal(1, f.Tries);
    }

    [Fact]
    public async Task Finds_the_transport_by_itself()
    {
        var camera = Rtsp();
        var r = await Connect(new Scripted(c => c.RtspOverTcp ? "method SETUP failed: 461 Unsupported transport" : null), camera);
        Assert.Equal(StreamSetup.Outcome.Works, r.Outcome);
        Assert.False(r.Camera.RtspOverTcp);
        Assert.True(camera.RtspOverTcp); // the caller's own copy is left alone
    }

    [Fact]
    public async Task A_refused_connection_is_not_tried_twice()
    {
        var f = new Scripted(_ => "Connection refused");
        var r = await Connect(f, Rtsp());
        Assert.Equal(StreamSetup.Outcome.Failed, r.Outcome);
        Assert.Equal(1, f.Tries);
        Assert.Equal("The camera refused the connection. Check the address and port.", r.Message);
    }

    [Theory]
    [InlineData("https://webcams.example.com/pier", "Server returned 403 Forbidden (access denied)", "Failed")]
    [InlineData("https://webcams.example.com/pier", "Server returned 429 Too Many Requests", "Failed")]
    [InlineData("https://webcams.example.com/pier", "Server returned 401 Unauthorized", "NeedsSignIn")]
    [InlineData("http://192.168.1.50/", "Server returned 403 Forbidden (access denied)", "NeedsSignIn")]
    public async Task A_website_that_refuses_apps_is_not_asking_for_a_password(string address, string error, string outcome)
    {
        var r = await Connect(new Scripted(_ => error), new CameraDefinition { Kind = CameraKind.Http, Address = address });
        Assert.Equal(outcome, r.Outcome.ToString());
        if (outcome == "Failed") Assert.StartsWith(SourceProblems.WebsiteRefuses, r.Message);
    }

    [Theory]
    [InlineData("[in#0 @ 000001fa94010c40] Error opening input: Invalid data found when processing input", "doesn't give a video")]
    [InlineData("Error opening input file https://cams.example.com/CCTV-401/404. | Invalid data found when processing input", "doesn't give a video")]
    [InlineData("Error opening input file https://cams.example.com/pier. | Server returned 403 Forbidden (access denied)", "That website doesn't let")]
    [InlineData("Error opening input file http://192.168.1.50/. | Server returned 403 Forbidden (access denied)", "wouldn't let LiveBackdrop in")]
    [InlineData("Server returned 401 Unauthorized", "turned down")]
    [InlineData("https://cams.example.com/pier", "The stream stopped")]
    public void Numbers_that_look_like_error_codes_do_not_mislead(string raw, string says) => Assert.Contains(says, SourceProblems.Explain(raw));

    [Fact]
    public async Task Asks_for_a_sign_in_only_when_the_camera_does()
    {
        var f = new Scripted(_ => "method DESCRIBE failed: 401 Unauthorized");
        Assert.Equal(StreamSetup.Outcome.NeedsSignIn, (await Connect(f, Rtsp())).Outcome);
        var signedIn = Rtsp();
        signedIn.Username = "me";
        Assert.Equal(StreamSetup.Outcome.WrongSignIn, (await Connect(f, signedIn)).Outcome);
    }

    [Theory]
    [InlineData("rtsp://me:p%40ss@192.0.2.5/live?x=1", "rtsp://192.0.2.5/live?x=1", "me", "p@ss")]
    [InlineData("http://me@192.0.2.5", "http://192.0.2.5", "me", null)]
    [InlineData("http://192.0.2.5/a@b", "http://192.0.2.5/a@b", null, null)]
    public void Takes_a_sign_in_out_of_the_address(string typed, string address, string? user, string? password)
    {
        var c = new CameraDefinition { Kind = CameraKind.Http, Address = typed };
        StreamSetup.TakeSignIn(c, PlainTextSecretProtector.Instance);
        Assert.Equal((address, user, password), (c.Address, c.Username, c.ProtectedPassword));
    }

    /// <summary>The whole way, with the real ffmpeg: a camera whose page and video want a sign-in, or only its video does.</summary>
    [Theory]
    [InlineData(FakeCamera.Auth.Basic, "/")]
    [InlineData(FakeCamera.Auth.Digest, "/")]
    [InlineData(FakeCamera.Auth.Basic, "/cam/")]
    [InlineData(FakeCamera.Auth.Digest, "/cam/")]
    public async Task Sets_up_a_camera_with_a_password_from_its_web_page(FakeCamera.Auth auth, string locked)
    {
        if (FfmpegLocator.Find() is not { } ffmpeg) return;
        using var camera = new FakeCamera(("/", "text/html", "<img src='/cam/live'>"),
            ("/cam/live", "multipart/x-mixed-replace;boundary=ffmpeg", await FakeCamera.VideoAsync(ffmpeg))) { SignIn = auth, Locked = locked };
        var factory = new FfmpegFrameSourceFactory(ffmpeg, PlainTextSecretProtector.Instance);
        var typed = new CameraDefinition { Kind = CameraKind.Http, Address = camera.Address };
        Assert.Equal(StreamSetup.Outcome.NeedsSignIn, (await Connect(factory, typed)).Outcome);
        (typed.Username, typed.ProtectedPassword) = (FakeCamera.User, "wrong");
        Assert.Equal(StreamSetup.Outcome.WrongSignIn, (await Connect(factory, typed)).Outcome);
        typed.ProtectedPassword = FakeCamera.Password;
        var r = await Connect(factory, typed);
        Assert.True(r.Outcome == StreamSetup.Outcome.Works, r.Raw);
    }

    [Fact]
    public async Task Finds_the_video_when_the_path_is_wrong()
    {
        if (FfmpegLocator.Find() is not { } ffmpeg) return;
        using var camera = new FakeCamera(("/", "text/html", "<img src='/cam/live'>"),
            ("/cam/live", "multipart/x-mixed-replace;boundary=ffmpeg", await FakeCamera.VideoAsync(ffmpeg)));
        var r = await Connect(new FfmpegFrameSourceFactory(ffmpeg, PlainTextSecretProtector.Instance),
            new CameraDefinition { Kind = CameraKind.Http, Address = camera.Address + "stream" });
        Assert.True(r.Outcome == StreamSetup.Outcome.Works, r.Raw);
    }

    /// <summary>Gives one picture, or fails with what <paramref name="error"/> says for the camera.</summary>
    private sealed class Scripted(Func<CameraDefinition, string?> error) : IFrameSourceFactory
    {
        public int Tries { get; private set; }
        public IFrameSource Create(CameraDefinition camera, DecodeTarget target) { Tries++; return new Source(error(camera), target); }

        private sealed class Source(string? error, DecodeTarget t) : IFrameSource
        {
            public string Description => "scripted";
            public Task RunAsync(FrameCallback onFrame, CancellationToken ct)
            {
                if (error is not null) throw new FrameSourceException(error);
                onFrame(new Frame(t.Width, t.Height));
                return Task.CompletedTask;
            }
            public void Dispose() { }
        }
    }
}
