using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Wyze;

namespace LiveBackdrop.Core.Sources;

/// <summary>Turns a saved <see cref="CameraDefinition"/> into a runnable frame source.</summary>
public interface IFrameSourceFactory
{
    IFrameSource Create(CameraDefinition camera, DecodeTarget target);
}

public sealed class FfmpegFrameSourceFactory : IFrameSourceFactory
{
    private readonly string _ffmpeg;
    private readonly ISecretProtector _secrets;
    private readonly IStreamRelay? _relay, _gwell;

    /// <param name="relay">Needed for Wyze cameras (the bundled go2rtc); null disables them.</param>
    /// <param name="gwell">Needed for Wyze's Gwell cameras (the bundled gwell-proxy); null disables them.</param>
    public FfmpegFrameSourceFactory(string ffmpegPath, ISecretProtector secrets, IStreamRelay? relay = null, IStreamRelay? gwell = null)
    {
        _ffmpeg = ffmpegPath;
        _secrets = secrets;
        _relay = relay;
        _gwell = gwell;
    }

    public IFrameSource Create(CameraDefinition camera, DecodeTarget target)
    {
        string? secret = string.IsNullOrEmpty(camera.ProtectedPassword) ? null : _secrets.Unprotect(camera.ProtectedPassword);

        if (camera.Kind == CameraKind.Wyze && GwellStreamUrl.IsGwell(camera.Address))
        {
            if (_gwell is null) throw new FrameSourceException("This Wyze camera needs gwell-proxy, which wasn't found next to LiveBackdrop. Download LiveBackdrop again.");
            var id = WyzeStreamUrl.Mac(camera.Address) ?? camera.Id;
            var name = "gwell_" + new string(id.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return new RelayedFrameSource(_gwell, name, camera.Address, url =>
            {
                var http = new CameraDefinition { Kind = CameraKind.Http, Address = url, Name = camera.Name };
                return new FfmpegFrameSource(_ffmpeg, FfmpegArguments.ForStream(http, url, target), target.Width, target.Height, $"{camera.Name} (Wyze)");
            }, $"{camera.Name} (Wyze)");
        }

        if (camera.Kind == CameraKind.Wyze)
        {
            if (_relay is null) throw new FrameSourceException("Wyze streaming isn't available: go2rtc wasn't found next to LiveBackdrop.");
            if (string.IsNullOrEmpty(secret)) throw new FrameSourceException("This Wyze camera's key is missing. Refresh it from your Wyze account.");
            var source = WyzeStreamUrl.WithKey(camera.Address, secret);
            var name = "wyze_" + new string((WyzeStreamUrl.Mac(camera.Address) ?? camera.Id).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return new RelayedFrameSource(_relay, name, source, url =>
            {
                var rtsp = new CameraDefinition { Kind = CameraKind.Rtsp, Address = url, RtspOverTcp = true, Name = camera.Name };
                return new FfmpegFrameSource(_ffmpeg, FfmpegArguments.ForStream(rtsp, url, target), target.Width, target.Height, $"{camera.Name} (Wyze)");
            }, $"{camera.Name} (Wyze)");
        }

        if (camera.Kind is CameraKind.WindowsCamera or CameraKind.MacCamera)
            throw new FrameSourceException("This camera is captured by the LiveBackdrop app itself, not ffmpeg.");

        string address = camera.Address.Trim();
        if (camera.Kind is CameraKind.Rtsp or CameraKind.Http)
            address = FfmpegArguments.WithCredentials(address, camera.Username, secret);
        var args = FfmpegArguments.ForStream(camera, address, target);
        return new FfmpegFrameSource(_ffmpeg, args, target.Width, target.Height, $"{camera.Name} ({FfmpegArguments.Redact(address)})");
    }
}

/// <summary>Asks a relay (go2rtc) for a local URL, then decodes that.</summary>
public sealed class RelayedFrameSource : IFrameSource
{
    private readonly IStreamRelay _relay;
    private readonly string _name, _source;
    private readonly Func<string, IFrameSource> _inner;
    private IFrameSource? _current;

    public string Description { get; }

    public RelayedFrameSource(IStreamRelay relay, string name, string source, Func<string, IFrameSource> inner, string description)
    {
        _relay = relay; _name = name; _source = source; _inner = inner;
        Description = description;
    }

    public async Task RunAsync(FrameCallback onFrame, CancellationToken cancellationToken)
    {
        string url;
        try { url = await _relay.PrepareAsync(_name, _source, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new FrameSourceException("Couldn't start the Wyze stream: " + ex.Message, ex);
        }
        _current = _inner(url);
        await _current.RunAsync(onFrame, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _current?.Dispose();
}
