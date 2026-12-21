using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.App;

/// <summary>
/// The application's brain, shared by the main window and the tray menu:
/// owns settings, the render pipeline and the virtual camera, and applies
/// every change live. All public members are called on the UI thread.
/// </summary>
public sealed class AppController : IDisposable
{
    private readonly SettingsStore _store;
    private readonly System.Windows.Forms.Timer _saveTimer;
    private BackdropPipeline? _pipeline;
    private ObsVirtualCameraSink? _vcam;
    private int _previewUsers;
    private CancellationTokenSource? _fallbackLoad;

    public AppSettings Settings { get; }
    public FileLogger Log { get; }
    public ISecretProtector Secrets { get; } = new DpapiSecretProtector();
    public string? FfmpegPath { get; private set; }
    public static HttpClient Http { get; } = new() { Timeout = TimeSpan.FromSeconds(30) };

    public bool VirtualCameraOn => _vcam is not null;
    public BackdropPipeline? Pipeline => _pipeline;
    public PipelineStatus? LastStatus { get; private set; }

    /// <summary>Raised on the UI thread.</summary>
    public event Action<PipelineStatus>? StatusChanged;
    /// <summary>Raised on the UI thread when settings change from anywhere (tray, hotkey, window).</summary>
    public event Action? SettingsChanged;
    public event Action<bool>? VirtualCameraChanged;
    /// <summary>Raised on the render thread; see <see cref="BackdropPipeline.FrameReady"/>.</summary>
    public event Action<Frame>? FrameReady;

    private readonly SynchronizationContext _ui;

    public AppController(SettingsStore store, AppSettings settings, FileLogger log)
    {
        _store = store;
        Settings = settings;
        Log = log;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _saveTimer = new System.Windows.Forms.Timer { Interval = 600 };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
        FfmpegPath = FfmpegLocator.Find(settings.FfmpegPath);
    }

    public bool HasFfmpeg => FfmpegPath is not null;
    public string? ModelPath => ModelStore.Find(Settings.ModelPath);

    public IFrameSourceFactory CreateSourceFactory() =>
        new FfmpegFrameSourceFactory(FfmpegPath ?? throw new InvalidOperationException("ffmpeg was not found."), Secrets);

    public void RefreshFfmpeg()
    {
        FfmpegPath = FfmpegLocator.Find(Settings.FfmpegPath);
        if (_pipeline is not null) RebuildPipeline();
    }

    // ---- Lifetime -------------------------------------------------------

    /// <summary>The pipeline only runs while someone needs it: an open preview or the virtual camera.</summary>
    public void AcquirePreview() { _previewUsers++; UpdateRunning(); }
    public void ReleasePreview() { _previewUsers = Math.Max(0, _previewUsers - 1); UpdateRunning(); }

    private void UpdateRunning()
    {
        bool want = _previewUsers > 0 || _vcam is not null;
        if (want && HasFfmpeg)
        {
            EnsurePipeline();
            _pipeline!.Start();
        }
        else _pipeline?.Stop();
    }

    private void EnsurePipeline()
    {
        if (_pipeline is not null) return;
        var s = Settings;
        double aspect = s.OutputWidth / (double)s.OutputHeight;
        _pipeline = new BackdropPipeline(s.OutputWidth, s.OutputHeight, s.OutputFps, CreateSourceFactory(),
            () => new RvmSegmenter(ModelStore.Find(s.ModelPath) ?? throw new FileNotFoundException("The background-removal model hasn't been downloaded yet."),
                s.SegmentationWidth, aspect, s.UseGpu, Log),
            Policy(), Log);
        _pipeline.StatusChanged += st => _ui.Post(_ => { LastStatus = st; StatusChanged?.Invoke(st); }, null);
        _pipeline.FrameReady += f => FrameReady?.Invoke(f);
        _pipeline.Effects = EffectSettings.From(s);
        _pipeline.SetForeground(s.FindCamera(s.ForegroundCameraId));
        _pipeline.SetBackground(s.FindCamera(s.BackgroundCameraId));
        if (_vcam is not null) _pipeline.AddSink(_vcam);
        _ = LoadFallbackAsync();
    }

    /// <summary>Needed after output size, fps, ffmpeg or engine changes.</summary>
    public void RebuildPipeline()
    {
        bool wasVcam = _vcam is not null;
        if (wasVcam) StopVirtualCamera();
        _pipeline?.Dispose();
        _pipeline = null;
        if (wasVcam) StartVirtualCamera();
        UpdateRunning();
    }

    private ReconnectPolicy Policy() => new(Settings.AutomaticRecovery, StallTimeout: TimeSpan.FromSeconds(Settings.StallTimeoutSeconds));

    // ---- Live changes ---------------------------------------------------

    public void ApplyEffects()
    {
        if (_pipeline is not null) _pipeline.Effects = EffectSettings.From(Settings);
        Changed();
    }

    public void SetForeground(string? cameraId)
    {
        Settings.ForegroundCameraId = cameraId;
        _pipeline?.SetForeground(Settings.FindCamera(cameraId));
        Changed();
    }

    public void SetBackground(string? cameraId)
    {
        Settings.BackgroundCameraId = cameraId;
        _pipeline?.SetBackground(Settings.FindCamera(cameraId));
        Log.Info($"Background switched to {Settings.FindCamera(cameraId)?.Name ?? "fallback image"}");
        Changed();
    }

    public void SetAutomaticRecovery(bool on)
    {
        Settings.AutomaticRecovery = on;
        _pipeline?.SetReconnectPolicy(Policy());
        Changed();
    }

    public void SetFallbackImage(string? path)
    {
        Settings.FallbackImagePath = string.IsNullOrWhiteSpace(path) ? null : path;
        _ = LoadFallbackAsync();
        Changed();
    }

    /// <summary>Cameras were added, edited or removed.</summary>
    public void CamerasChanged()
    {
        Settings.Normalize();
        // Re-apply so an edited address or password takes effect immediately.
        _pipeline?.SetForeground(Settings.FindCamera(Settings.ForegroundCameraId));
        _pipeline?.SetBackground(Settings.FindCamera(Settings.BackgroundCameraId));
        Changed();
    }

    public void ModelInstalled() => _pipeline?.ReloadSegmenter();

    /// <summary>Background choices in hotkey order: index 0 = fallback only, then live cameras.</summary>
    public IReadOnlyList<CameraDefinition> BackgroundCandidates =>
        Settings.Cameras.Where(c => c.Id != Settings.ForegroundCameraId).ToList();

    private async Task LoadFallbackAsync()
    {
        _fallbackLoad?.Cancel();
        var cts = _fallbackLoad = new CancellationTokenSource();
        var pipeline = _pipeline;
        if (pipeline is null) return;

        var path = Settings.FallbackImagePath;
        if (string.IsNullOrEmpty(path) || FfmpegPath is null) { pipeline.SetFallback(null); return; }
        try
        {
            var frame = await FfmpegImageLoader.LoadAsync(FfmpegPath, path, pipeline.Width, pipeline.Height, cts.Token);
            if (!cts.IsCancellationRequested) pipeline.SetFallback(frame);
        }
        catch (Exception ex) when (!cts.IsCancellationRequested)
        {
            Log.Error($"Could not load fallback image '{path}': {ex.Message}");
            pipeline.SetFallback(null);
        }
    }

    // ---- Virtual camera -------------------------------------------------

    /// <summary>Returns null on success, or a message explaining what is wrong.</summary>
    public string? StartVirtualCamera()
    {
        if (_vcam is not null) return null;
        if (!HasFfmpeg) return "ffmpeg was not found. Put ffmpeg.exe next to LiveBackdrop.exe or set its path in Options.";
        if (!ObsVirtualCameraSink.IsDriverInstalled())
            return "The virtual camera driver isn't installed. Install OBS Studio (free, obsproject.com) once — LiveBackdrop uses its camera driver; OBS itself doesn't need to run.";
        try
        {
            _vcam = new ObsVirtualCameraSink(Settings.OutputWidth, Settings.OutputHeight, Settings.OutputFps);
        }
        catch (Exception ex)
        {
            Log.Error("Virtual camera failed to start: " + ex.Message);
            return ex.Message;
        }
        EnsurePipeline();
        _pipeline!.AddSink(_vcam);
        UpdateRunning();
        Log.Info("Virtual camera started");
        VirtualCameraChanged?.Invoke(true);
        return null;
    }

    public void StopVirtualCamera()
    {
        if (_vcam is null) return;
        _pipeline?.RemoveSink(_vcam);
        _vcam.Dispose();
        _vcam = null;
        Log.Info("Virtual camera stopped");
        UpdateRunning();
        VirtualCameraChanged?.Invoke(false);
    }

    // ---- Persistence ----------------------------------------------------

    private void Changed()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
        SettingsChanged?.Invoke();
    }

    public void SaveNow()
    {
        try { _store.Save(Settings); }
        catch (Exception ex) { Log.Error("Could not save settings: " + ex.Message); }
    }

    public void Dispose()
    {
        _saveTimer.Stop();
        SaveNow();
        StopVirtualCamera();
        _pipeline?.Dispose();
        _pipeline = null;
        _saveTimer.Dispose();
    }
}
