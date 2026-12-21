using System.Runtime.InteropServices;
using System.Text.Json;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.Platform;

public sealed record MacCameraInfo(string Id, string Name);

/// <summary>The Mac's own cameras (built-in, USB, Continuity Camera), through AVFoundation.</summary>
public static unsafe class MacCameras
{
    public static IReadOnlyList<MacCameraInfo> List()
    {
        if (!MacNative.Available) return Array.Empty<MacCameraInfo>();
        var json = MacNative.ReadString(&MacNative.lb_cameras_json);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray()
            .Select(e => new MacCameraInfo(e.GetProperty("id").GetString() ?? "", e.GetProperty("name").GetString() ?? "Camera"))
            .Where(c => c.Id.Length > 0)
            .ToList();
    }

    /// <summary>Whether macOS lets LiveBackdrop use cameras; asks the first time.</summary>
    public static Task<bool> EnsureAccessAsync()
    {
        if (!MacNative.Available) return Task.FromResult(false);
        switch (MacNative.lb_camera_authorization())
        {
            case 3: return Task.FromResult(true);
            case 1 or 2: return Task.FromResult(false);
        }
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc(tcs);
        MacNative.lb_camera_request(&OnAccess, GCHandle.ToIntPtr(handle));
        return tcs.Task;
    }

    public static bool AccessDenied => MacNative.Available && MacNative.lb_camera_authorization() is 1 or 2;

    [UnmanagedCallersOnly]
    private static void OnAccess(IntPtr context, int granted)
    {
        var handle = GCHandle.FromIntPtr(context);
        var tcs = (TaskCompletionSource<bool>)handle.Target!;
        handle.Free();
        tcs.TrySetResult(granted != 0);
    }
}

/// <summary>Captures one Mac camera, scaled and cropped to the pipeline's size like every other source.</summary>
public sealed class MacCameraFrameSource : IFrameSource
{
    private readonly string _deviceId;
    private readonly DecodeTarget _target;
    private readonly Frame _out;
    private FrameCallback? _onFrame;
    private TaskCompletionSource? _done;

    public string Description { get; }

    public MacCameraFrameSource(string deviceId, string name, DecodeTarget target)
    {
        _deviceId = deviceId;
        _target = target;
        _out = new Frame(target.Width, target.Height);
        Description = $"{name} (Mac camera)";
    }

    public async Task RunAsync(FrameCallback onFrame, CancellationToken cancellationToken)
    {
        if (!await MacCameras.EnsureAccessAsync().ConfigureAwait(false))
            throw new FrameSourceException("LiveBackdrop isn't allowed to use the camera. Allow it in System Settings → Privacy & Security → Camera.");
        _onFrame = onFrame;
        _done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var self = GCHandle.Alloc(this);
        IntPtr capture = Open(GCHandle.ToIntPtr(self));
        if (capture == IntPtr.Zero)
        {
            self.Free();
            throw new FrameSourceException(MacNative.LastError is { Length: > 0 } e ? e : "The camera wouldn't start.");
        }
        try
        {
            using (cancellationToken.Register(() => _done.TrySetResult()))
                await _done.Task.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            MacNative.lb_capture_close(capture); // no callback runs after this
            self.Free();
        }
    }

    private unsafe IntPtr Open(IntPtr context) =>
        MacNative.lb_capture_open(_deviceId, _target.Width, _target.Height, _target.Fps, &OnFrame, &OnStopped, context);

    [UnmanagedCallersOnly]
    private static unsafe void OnFrame(IntPtr context, byte* pixels, int width, int height, int stride)
    {
        var me = (MacCameraFrameSource)GCHandle.FromIntPtr(context).Target!;
        try
        {
            var src = new ReadOnlySpan<byte>(pixels, stride * (height - 1) + width * 4);
            FrameScaler.CoverInto(src, width, height, stride, me._out, me._target.Mirror);
            me._onFrame?.Invoke(me._out);
        }
        catch (Exception ex)
        {
            me._done?.TrySetException(ex);
        }
    }

    [UnmanagedCallersOnly]
    private static unsafe void OnStopped(IntPtr context, byte* message)
    {
        var me = (MacCameraFrameSource)GCHandle.FromIntPtr(context).Target!;
        me._done?.TrySetException(new FrameSourceException(Marshal.PtrToStringUTF8((IntPtr)message) ?? "The camera stopped."));
    }

    public void Dispose() { }
}

/// <summary>ffmpeg for everything except <see cref="CameraKind.MacCamera"/>, which is captured directly.</summary>
public sealed class MacFrameSourceFactory : IFrameSourceFactory
{
    private readonly IFrameSourceFactory? _ffmpeg;
    public MacFrameSourceFactory(IFrameSourceFactory? ffmpeg) => _ffmpeg = ffmpeg;

    public IFrameSource Create(CameraDefinition camera, DecodeTarget target)
    {
        if (camera.Kind == CameraKind.MacCamera) return new MacCameraFrameSource(camera.Address, camera.Name, target);
        return (_ffmpeg ?? throw new FrameSourceException("ffmpeg wasn't found, so this camera can't be opened.")).Create(camera, target);
    }
}
