using System.Runtime.InteropServices.WindowsRuntime;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Sources;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace LiveBackdrop.App.Platform;

/// <summary>A camera as Windows' own camera system (Media Foundation) lists it.</summary>
public sealed record WindowsCameraInfo(string Id, string Name);

/// <summary>
/// Cameras that Windows supports natively. Most also appear through DirectShow,
/// which ffmpeg reads. Some appear only here: network cameras added in
/// Settings → Bluetooth &amp; devices → Cameras, and some newer devices. For those,
/// <see cref="WindowsCameraFrameSource"/> captures them directly.
/// </summary>
public static class WindowsCameras
{
    public static async Task<IReadOnlyList<WindowsCameraInfo>> ListAsync()
    {
        var all = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        return all
            .Where(d => d.IsEnabled)
            .Where(d => !FfmpegArguments.OwnOutputDeviceNames.Any(n => d.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Select(d => new WindowsCameraInfo(d.Id, d.Name))
            .ToList();
    }
}

/// <summary>Uses ffmpeg for everything except <see cref="CameraKind.WindowsCamera"/>, which it captures itself.</summary>
public sealed class AppFrameSourceFactory : IFrameSourceFactory
{
    private readonly IFrameSourceFactory? _ffmpeg;
    public AppFrameSourceFactory(IFrameSourceFactory? ffmpeg) => _ffmpeg = ffmpeg;

    public IFrameSource Create(CameraDefinition camera, DecodeTarget target)
    {
        if (camera.Kind == CameraKind.WindowsCamera) return new WindowsCameraFrameSource(camera.Address, camera.Name, target);
        return (_ffmpeg ?? throw new FrameSourceException("ffmpeg wasn't found, so this camera can't be opened.")).Create(camera, target);
    }
}

/// <summary>Captures one Windows camera through MediaCapture and a MediaFrameReader.</summary>
public sealed class WindowsCameraFrameSource : IFrameSource
{
    private readonly string _deviceId;
    private readonly DecodeTarget _target;
    private readonly object _gate = new();
    private byte[] _buffer = Array.Empty<byte>();
    private readonly Frame _out;

    public string Description { get; }

    public WindowsCameraFrameSource(string deviceId, string name, DecodeTarget target)
    {
        _deviceId = deviceId;
        _target = target;
        _out = new Frame(target.Width, target.Height);
        Description = $"{name} (Windows camera)";
    }

    public async Task RunAsync(FrameCallback onFrame, CancellationToken cancellationToken)
    {
        // Exclusive control lets us pick the capture format. If another app is already
        // using the camera, fall back to sharing whatever format it chose.
        var (capture, exclusive) = await InitializeAsync(cancellationToken).ConfigureAwait(false);
        MediaFrameReader? reader = null;
        try
        {
            var source = capture.FrameSources.Values
                .Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderBy(s => s.Info.MediaStreamType switch { MediaStreamType.VideoRecord => 0, MediaStreamType.VideoPreview => 1, _ => 2 })
                .FirstOrDefault() ?? throw new FrameSourceException("This camera has no colour video stream.");

            if (exclusive && PickFormat(source.SupportedFormats, _target) is { } format)
            {
                try { await source.SetFormatAsync(format).AsTask(cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { /* keep the camera's default */ }
            }

            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            capture.Failed += (_, e) => done.TrySetException(new FrameSourceException($"The camera stopped: {e.Message}"));

            reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8).AsTask(cancellationToken).ConfigureAwait(false);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += (r, _) =>
            {
                try { Deliver(r, onFrame); }
                catch (Exception ex) { done.TrySetException(ex); }
            };

            var status = await reader.StartAsync().AsTask(cancellationToken).ConfigureAwait(false);
            if (status != MediaFrameReaderStartStatus.Success)
                throw new FrameSourceException(status switch
                {
                    MediaFrameReaderStartStatus.DeviceNotAvailable => "The camera isn't available. Is it unplugged or offline?",
                    MediaFrameReaderStartStatus.ExclusiveControlNotAvailable => "Another app has exclusive use of this camera.",
                    _ => $"The camera wouldn't start ({status}).",
                });

            using (cancellationToken.Register(() => done.TrySetResult()))
                await done.Task.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            if (reader is not null)
            {
                try { await reader.StopAsync(); } catch { /* already stopped */ }
                reader.Dispose();
            }
            capture.Dispose();
        }
    }

    private void Deliver(MediaFrameReader reader, FrameCallback onFrame)
    {
        using var frame = reader.TryAcquireLatestFrame();
        var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (bitmap is null) return;

        SoftwareBitmap? converted = null;
        try
        {
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                bitmap = converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);

            int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
            lock (_gate) // frames can arrive on different threads; the callback expects one at a time
            {
                if (_buffer.Length < w * h * 4) _buffer = new byte[w * h * 4];
                var ibuffer = _buffer.AsBuffer();
                bitmap.CopyToBuffer(ibuffer);
                int stride = (int)ibuffer.Length / h;
                FrameScaler.CoverInto(_buffer, w, h, stride, _out, _target.Mirror);
                _out.TimestampMs = Environment.TickCount64;
                onFrame(_out);
            }
        }
        finally { converted?.Dispose(); }
    }

    private async Task<(MediaCapture Capture, bool Exclusive)> InitializeAsync(CancellationToken ct)
    {
        Exception? last = null;
        foreach (var mode in new[] { MediaCaptureSharingMode.ExclusiveControl, MediaCaptureSharingMode.SharedReadOnly })
        {
            var capture = new MediaCapture();
            try
            {
                await capture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = _deviceId,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                    SharingMode = mode,
                }).AsTask(ct).ConfigureAwait(false);
                return (capture, mode == MediaCaptureSharingMode.ExclusiveControl);
            }
            catch (UnauthorizedAccessException ex)
            {
                capture.Dispose();
                throw new FrameSourceException(
                    "Windows blocked camera access. Turn on Settings → Privacy & security → Camera → “Let desktop apps access your camera”.", ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                capture.Dispose();
                last = ex;
            }
        }
        throw new FrameSourceException("Couldn't open the camera: " + last?.Message, last);
    }

    /// <summary>
    /// The smallest uncompressed or MJPEG format that covers the output size at the
    /// target frame rate; failing that, the largest available.
    /// </summary>
    private static MediaFrameFormat? PickFormat(IReadOnlyList<MediaFrameFormat> formats, DecodeTarget target)
    {
        static double Fps(MediaFrameFormat f) => f.FrameRate is { Denominator: > 0 } r ? (double)r.Numerator / r.Denominator : 0;
        static int SubtypeRank(string s) => s.ToUpperInvariant() switch { "NV12" => 0, "YUY2" => 1, "MJPG" => 2, "RGB32" or "ARGB32" => 3, _ => 9 };

        var usable = formats.Where(f => f.VideoFormat is not null && SubtypeRank(f.Subtype) < 9).ToList();
        if (usable.Count == 0) return null;
        var fastEnough = usable.Where(f => Fps(f) >= target.Fps - 1).ToList();
        var pool = fastEnough.Count > 0 ? fastEnough : usable;

        var covering = pool.Where(f => f.VideoFormat.Width >= target.Width && f.VideoFormat.Height >= target.Height).ToList();
        return covering.Count > 0
            ? covering.OrderBy(f => (long)f.VideoFormat.Width * f.VideoFormat.Height).ThenBy(f => SubtypeRank(f.Subtype)).ThenBy(f => Fps(f)).First()
            : pool.OrderByDescending(f => (long)f.VideoFormat.Width * f.VideoFormat.Height).ThenBy(f => SubtypeRank(f.Subtype)).First();
    }

    public void Dispose() { }
}
