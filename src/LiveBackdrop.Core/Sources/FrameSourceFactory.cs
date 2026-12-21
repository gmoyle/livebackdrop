using LiveBackdrop.Core.Config;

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

    public FfmpegFrameSourceFactory(string ffmpegPath, ISecretProtector secrets)
    {
        _ffmpeg = ffmpegPath;
        _secrets = secrets;
    }

    public IFrameSource Create(CameraDefinition camera, DecodeTarget target)
    {
        string address = camera.Address.Trim();
        if (camera.Kind is CameraKind.Rtsp or CameraKind.Http)
        {
            string? password = string.IsNullOrEmpty(camera.ProtectedPassword) ? null : _secrets.Unprotect(camera.ProtectedPassword);
            address = FfmpegArguments.WithCredentials(address, camera.Username, password);
        }
        var args = FfmpegArguments.ForStream(camera, address, target);
        return new FfmpegFrameSource(_ffmpeg, args, target.Width, target.Height, $"{camera.Name} ({FfmpegArguments.Redact(address)})");
    }
}
