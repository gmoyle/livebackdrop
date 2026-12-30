using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Core.Wyze;

namespace LiveBackdrop.Host;

/// <summary>
/// The application's brain, shared by the main window and the tray menu:
/// owns settings, the render pipeline and the virtual camera, and applies
/// every change live. All public members are called on the UI thread.
/// </summary>
public sealed class AppController : IDisposable
{
    private readonly SettingsStore _store;
    private readonly UiTimer _saveTimer;
    private readonly UiTimer _usageTimer;
    private BackdropPipeline? _pipeline;
    private IVirtualCameraOutput? _vcam;
    private Go2RtcHost? _go2rtc;
    private GwellHost? _gwell;
    private WyzeSession? _wyzeSession;
    private readonly SemaphoreSlim _wyzeSignIn = new(1, 1);
    private int _previewUsers;
    private CancellationTokenSource? _fallbackLoad;

    public AppSettings Settings { get; }
    public FileLogger Log { get; }
    public ISecretProtector Secrets => Platform.Secrets;
    public IAppPlatform Platform { get; }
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
    /// <remarks>
    /// The pipeline is only subscribed while someone here is, so with no window
    /// showing a preview the finished picture can stay on the GPU.
    /// </remarks>
    public event Action<Frame>? FrameReady
    {
        add { lock (_frameGate) { _frameReady += value; AttachFrames(); } }
        remove { lock (_frameGate) { _frameReady -= value; AttachFrames(); } }
    }
    private Action<Frame>? _frameReady;
    private readonly object _frameGate = new();
    private BackdropPipeline? _framesFrom;
    private void ForwardFrame(Frame f) => _frameReady?.Invoke(f);

    private void AttachFrames()
    {
        lock (_frameGate)
        {
            var want = _frameReady is null ? null : _pipeline;
            if (ReferenceEquals(want, _framesFrom)) return;
            if (_framesFrom is not null) _framesFrom.FrameReady -= ForwardFrame;
            if (want is not null) want.FrameReady += ForwardFrame;
            _framesFrom = want;
        }
    }

    private readonly SynchronizationContext _ui;

    /// <summary>Must be made on the UI thread, after the UI toolkit has installed its <see cref="SynchronizationContext"/>.</summary>
    public AppController(IAppPlatform platform, SettingsStore store, AppSettings settings, FileLogger log)
    {
        Platform = platform;
        _store = store;
        Settings = settings;
        Log = log;
        _ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Create the AppController on the UI thread.");
        _saveTimer = new UiTimer(_ui, 600);
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
        _usageTimer = new UiTimer(_ui, 400); // also how quickly an app opening the camera wakes us
        _usageTimer.Tick += (_, _) => UpdateVirtualCameraUsage();
        _usageTimer.Start();
        settings.Normalize(); // every source has a role from here on (older settings are migrated)
        FfmpegPath = FfmpegLocator.Find(settings.FfmpegPath);
        var go2rtc = platform.FindGo2Rtc();
        if (go2rtc is not null)
            _go2rtc = new Go2RtcHost(go2rtc, Path.Combine(Path.GetTempPath(), "LiveBackdrop-relay-" + Environment.ProcessId), log);
        else
            log.Warn("go2rtc not found next to LiveBackdrop: Wyze cameras won't stream.");
        if (GwellHost.Find() is { } gwell)
            _gwell = new GwellHost(gwell, MintGwellCredentialAsync, log);
        else
            log.Warn("gwell-proxy not found next to LiveBackdrop: Wyze Cam OG and Window Cam won't stream.");
        CleanPlates = _plates.LoadAll(settings.ForegroundCameraId);
    }

    public bool HasWyzeSupport => _go2rtc is not null;
    public bool HasGwellSupport => _gwell is not null;

    public bool HasFfmpeg => FfmpegPath is not null;
    public string? ModelPath => ModelStore.Find(Settings.ModelPath);

    /// <summary>Background removal can't run until the model is downloaded.</summary>
    public bool NeedsModel => Platform.SegmenterNeedsModel(Settings) && ModelPath is null;

    public IFrameSourceFactory CreateSourceFactory() =>
        Platform.Sources(FfmpegPath is null ? null : new FfmpegFrameSourceFactory(FfmpegPath, Secrets, _go2rtc, _gwell, new LanAddressFinder(Log).FindAsync));

    public void RefreshFfmpeg()
    {
        FfmpegPath = FfmpegLocator.Find(Settings.FfmpegPath);
        if (_pipeline is not null) RebuildPipeline();
    }

    // ---- Lifetime -------------------------------------------------------

    /// <summary>The pipeline only runs while someone needs it: an open preview or the virtual camera.</summary>
    public void AcquirePreview() { _previewUsers++; UpdateRunning(); }
    public void ReleasePreview() { _previewUsers = Math.Max(0, _previewUsers - 1); UpdateRunning(); }

    /// <summary>How long to keep going after the last app lets go of the camera (Zoom and Teams reopen it when you change settings).</summary>
    private static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(8);
    private long _lastWatchedTick = long.MinValue / 2;

    /// <summary>
    /// The virtual camera is on, but nothing is being processed because no app is
    /// showing it: it starts by itself when one does.
    /// </summary>
    public bool VirtualCameraOnStandby => _vcam is not null && OnDemand && _pipeline?.IsRunning != true;

    /// <summary>On-demand needs to know when it's watched; OBS's Windows driver can't tell us.</summary>
    private bool OnDemand => Settings.CameraOnDemand && _vcam?.ReportsUsage == true;

    private void UpdateRunning()
    {
        bool watched = VirtualCameraInUse == true || Environment.TickCount64 - _lastWatchedTick < (long)IdleAfter.TotalMilliseconds;
        bool cameraNeeds = _vcam is not null && (!OnDemand || watched);
        bool want = _previewUsers > 0 || cameraNeeds;
        bool wasRunning = _pipeline?.IsRunning == true;
        if (want && HasFfmpeg)
        {
            EnsurePipeline();
            _pipeline!.Start();
            if (!wasRunning && _vcam is not null && OnDemand && _previewUsers == 0)
                Log.Info($"Woke up for {VirtualCameraUser ?? "an app"}");
        }
        else if (_pipeline?.IsRunning == true)
        {
            // Idling with the camera still on: keep the model loaded for a quick wake-up.
            _pipeline.Stop(keepModel: _vcam is not null);
            _vcam?.Standby();
        }
        else if (_vcam is null) _pipeline?.UnloadModel();
        if (wasRunning != (_pipeline?.IsRunning == true)) StandbyChanged?.Invoke();
    }

    /// <summary>The camera went on or off standby (see <see cref="VirtualCameraOnStandby"/>).</summary>
    public event Action? StandbyChanged;

    private void EnsurePipeline()
    {
        if (_pipeline is not null) return;
        var s = Settings;
        double aspect = s.OutputWidth / (double)s.OutputHeight;
        _pipeline = new BackdropPipeline(s.OutputWidth, s.OutputHeight, s.OutputFps, CreateSourceFactory(),
            () =>
            {
                ISegmenter rvm = Platform.CreateSegmenter(s, aspect, Log);
                if (s.FocusOnPerson) rvm = new FocusedSegmenter(rvm);
                return s.SkipStillFrames ? new StillnessGate(rvm) : rvm;
            },
            Policy(), Log);
        if (s.UseGpu) _pipeline.GpuEffectsFactory = () => Platform.CreateGpuEffects(s.OutputWidth & ~1, s.OutputHeight & ~1, Log);
        _pipeline.StatusChanged += st => _ui.Post(_ => { LastStatus = st; StatusChanged?.Invoke(st); ConsiderSuggestingCleanPlate(st); }, null);
        AttachFrames();
        _pipeline.Effects = EffectSettings.From(s);
        _pipeline.SetForeground(s.FindCamera(s.ForegroundCameraId));
        _pipeline.SetBackground(s.FindCamera(s.BackgroundCameraId));
        LoadCleanPlates();
        _pipeline.SetDaylightLoop(DaylightFor(s.BackgroundCameraId));
        _pipeline.LiveBackgroundFrame += OnLiveBackgroundFrame;
        if (_vcam is not null) _pipeline.AddSink(_vcam);
        ApplyAway();
        _ = LoadFallbackAsync();
    }

    /// <summary>Needed after output size, fps, ffmpeg or engine changes.</summary>
    public void RebuildPipeline()
    {
        bool wasVcam = _vcam is not null;
        if (wasVcam) StopVirtualCamera();
        _pipeline?.Dispose();
        _pipeline = null;
        AttachFrames();
        if (wasVcam) StartVirtualCamera();
        UpdateRunning();
    }

    private ReconnectPolicy Policy() => new(Settings.AutomaticRecovery, StallTimeout: TimeSpan.FromSeconds(Settings.StallTimeoutSeconds));

    // ---- Be right back ---------------------------------------------------

    /// <summary>You're away: the meeting sees a card over the background, or a frozen picture.</summary>
    public bool Away { get; private set; }

    public event Action? AwayChanged;

    public void ToggleAway() => SetAway(!Away);

    public void SetAway(bool on)
    {
        if (Away == on) return;
        Away = on;
        ApplyAway();
        AwayChanged?.Invoke();
    }

    /// <summary>The style or message changed: redraw if away.</summary>
    public void AwaySettingsChanged()
    {
        if (Away) ApplyAway();
        Changed();
    }

    private void ApplyAway()
    {
        if (_pipeline is null) return;
        if (!Away) { _pipeline.SetAway(Hidden ? AwayMode.Hidden : AwayMode.Off); return; }
        if (Settings.AwayStyle == AwayMode.Frozen) { _pipeline.SetAway(AwayMode.Frozen); return; }
        Frame? card = null;
        try { card = Platform.RenderAwayCard(_pipeline.Width, _pipeline.Height, Settings.AwayMessage); }
        catch (Exception ex) { Log.Warn($"Couldn't draw the 'Be right back' card: {ex.Message}"); }
        _pipeline.SetAway(AwayMode.Card, card);
    }

    // ---- Hide me ---------------------------------------------------

    /// <summary>
    /// Only the background shows, live, with you taken out and nothing over it: for when the view
    /// matters more than the person. Be right back, when it's on too, wins.
    /// </summary>
    public bool Hidden { get; private set; }

    public event Action? HiddenChanged;

    public void ToggleHidden() => SetHidden(!Hidden);

    public void SetHidden(bool on)
    {
        if (Hidden == on) return;
        Hidden = on;
        ApplyAway();
        HiddenChanged?.Invoke();
    }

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
        LoadCleanPlates();
        Changed();
    }

    public void SetBackground(string? cameraId)
    {
        Settings.BackgroundCameraId = cameraId;
        _pipeline?.SetBackground(Settings.FindCamera(cameraId));
        _pipeline?.SetDaylightLoop(DaylightFor(cameraId));
        Log.Info($"Background switched to {Settings.FindCamera(cameraId)?.Name ?? "the backup"}");
        Changed();
    }

    // ---- Always daylight -------------------------------------------------

    private static readonly string DaylightDir = AppPaths.LocalSub("daylight");
    private volatile DaylightRecorder? _recorder;
    private string? _recordingFor;
    private DateTime _lastRecordAttempt = DateTime.MinValue;
    private double _recordingQuality;
    private volatile DaylightState? _dayState;
    private string? _dayStateFor;
    private DateTime _dayStateSaved = DateTime.MinValue;
    private static string DaylightStatePath(string cameraId) => Path.Combine(DaylightDir, cameraId + ".json");

    private static string DaylightPath(string cameraId) => Path.Combine(DaylightDir, cameraId + ".mp4");

    private static string? DaylightFor(string? cameraId) =>
        cameraId is not null && File.Exists(DaylightPath(cameraId)) ? DaylightPath(cameraId) : null;

    /// <summary>When the daytime recording of the current background was made, if there is one.</summary>
    public DateTime? DaylightRecordedAt =>
        DaylightFor(Settings.BackgroundCameraId) is { } p ? File.GetLastWriteTime(p) : null;

    /// <summary>Forget the recording of the current background (a new one is made around midday).</summary>
    public void DeleteDaylightRecording()
    {
        if (Settings.BackgroundCameraId is not { } id) return;
        _pipeline?.SetDaylightLoop(null);
        try { File.Delete(DaylightPath(id)); } catch (Exception ex) { Log.Warn("Couldn't delete the daylight recording: " + ex.Message); }
        // Keep what's known about the light (the best seen), forget the recording.
        if (_dayStateFor == id && _dayState is not null) { _dayState = _dayState with { RecordedAt = null, RecordedQuality = 0 }; SaveDayState(id); }
    }

    private void SaveDayState(string cam)
    {
        var state = _dayState;
        if (state is null) return;
        _dayStateSaved = DateTime.Now;
        _ui.Post(_ =>
        {
            try { state.Save(DaylightStatePath(cam)); }
            catch (Exception ex) { Log.Warn("Couldn't save the daylight state: " + ex.Message); }
        }, null);
    }

    /// <summary>
    /// Render thread: watches how good the light is and records a daylight clip
    /// the first time it's good, then when it's clearly better or the clip is a week old
    /// (<see cref="DaylightPlanner"/>).
    /// </summary>
    private void OnLiveBackgroundFrame(Frame frame, NightDetector night)
    {
        var rec = _recorder;
        string? cam = Settings.BackgroundCameraId;
        if (rec is not null)
        {
            if (cam != _recordingFor || night.IsNight) { rec.Cancel(); _recorder = null; }
            else rec.Offer(frame, Environment.TickCount64);
            return;
        }
        if (!Settings.AlwaysDaylight || cam is null || FfmpegPath is null) return;
        var now = DateTime.Now;
        if (night.IsNight) return;
        if (_dayStateFor != cam)
        {
            _dayState = DaylightState.Load(DaylightStatePath(cam));
            // A recording from before this existed counts as recorded then, of unknown quality.
            if (_dayState.RecordedAt is null && File.Exists(DaylightPath(cam)))
                _dayState = _dayState with { RecordedAt = File.GetLastWriteTime(DaylightPath(cam)) };
            _dayStateFor = cam;
        }
        double quality = DaylightPlanner.Quality(night.LastLuma, night.LastChroma);
        var before = _dayState!;
        _dayState = DaylightPlanner.Observe(before, quality, now);
        if (_dayState.Best > before.Best * 1.02 && now - _dayStateSaved > TimeSpan.FromMinutes(10)) SaveDayState(cam);
        if (now - _lastRecordAttempt < TimeSpan.FromHours(1)) return;
        if (!DaylightPlanner.ShouldRecord(_dayState, quality, now)) return;
        var path = DaylightPath(cam);
        _lastRecordAttempt = now;
        _recordingFor = cam;
        _recordingQuality = quality;
        Log.Info($"Recording the background in daylight for night-time (light quality {quality:0.00}, best seen {DaylightPlanner.FadedBest(_dayState, now):0.00})");
        var r = new DaylightRecorder(FfmpegPath, path, frame.Width, frame.Height, Log);
        r.Finished += (done, ok) =>
        {
            _ui.Post(_ =>
            {
                if (ReferenceEquals(_recorder, done)) _recorder = null;
                done.Dispose();
                if (ok && Settings.BackgroundCameraId == _recordingFor) _pipeline?.SetDaylightLoop(done.OutputPath);
                if (ok && _recordingFor is { } id && _dayStateFor == id && _dayState is not null)
                {
                    _dayState = _dayState with { RecordedAt = DateTime.Now, RecordedQuality = _recordingQuality };
                    SaveDayState(id);
                }
                DaylightChanged?.Invoke();
            }, null);
        };
        _recorder = r;
        r.Offer(frame, Environment.TickCount64);
    }

    public event Action? DaylightChanged;

    public void SetAutomaticRecovery(bool on)
    {
        Settings.AutomaticRecovery = on;
        _pipeline?.SetReconnectPolicy(Policy());
        Changed();
    }

    /// <summary>Marks a picture or video background as the backup (⌃⌥0, and shown when a background drops); null for none.</summary>
    public void SetBackup(string? sourceId)
    {
        foreach (var c in Settings.Cameras) c.IsBackup = c.Id == sourceId && c.Role == SourceRole.Background;
        Settings.Normalize();
        _pipeline?.SetBackground(Settings.FindCamera(Settings.BackgroundCameraId));
        _ = LoadFallbackAsync();
        Changed();
    }

    /// <summary>
    /// Saves a new source in a role. The first main camera is used straight away; so is the first
    /// background. A picture or video added when there's no backup becomes the backup.
    /// </summary>
    public void AddSource(CameraDefinition source, SourceRole role)
    {
        source.Role = role;
        if (role == SourceRole.Main) source.IsBackup = false;
        if (!Settings.Cameras.Contains(source)) Settings.Cameras.Add(source);
        Settings.Normalize();
        if (role == SourceRole.Main && Settings.ForegroundCameraId is null) { SetForeground(source.Id); return; }
        if (role == SourceRole.Background)
        {
            if (source.IsBackup) { SetBackup(source.Id); return; }
            if (Settings.BackgroundCameraId is null) { SetBackground(source.Id); return; }
        }
        CamerasChanged();
    }

    /// <summary>Forgets a source. If it was in use, its role falls back (no main camera, or the backup).</summary>
    public void RemoveSource(string sourceId)
    {
        var src = Settings.FindCamera(sourceId);
        if (src is null) return;
        bool wasBackup = src.IsBackup;
        Settings.Cameras.Remove(src);
        Settings.Normalize();
        if (wasBackup) _ = LoadFallbackAsync();
        CamerasChanged();
        if (Settings.ForegroundCameraId is null) LoadCleanPlates();
    }

    /// <summary>Moves a source one place up or down among the sources of its role (this sets the ⌃⌥ shortcut order).</summary>
    public void MoveSource(string sourceId, int delta)
    {
        var src = Settings.FindCamera(sourceId);
        if (src is null) return;
        var same = Settings.Cameras.Where(c => c.Role == src.Role).ToList();
        int i = same.IndexOf(src), j = i + delta;
        if (j < 0 || j >= same.Count) return;
        var other = same[j];
        int a = Settings.Cameras.IndexOf(src), b = Settings.Cameras.IndexOf(other);
        (Settings.Cameras[a], Settings.Cameras[b]) = (Settings.Cameras[b], Settings.Cameras[a]);
        Changed();
    }

    /// <summary>Opens the background in use afresh, now, instead of waiting for the next automatic retry.</summary>
    public void ReconnectBackground()
    {
        if (Settings.FindCamera(Settings.BackgroundCameraId) is not { } cam) return;
        Log.Info($"Reconnecting the background {cam.Name} (asked for)");
        _pipeline?.SetBackground(cam, force: true);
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

    // ---- Empty-room image (clean plate) ---------------------------------

    private readonly CleanPlateStore _plates = new(AppPaths.LocalSub("plates"));

    /// <summary>The saved empty-room pictures for the current foreground camera, oldest first.</summary>
    public IReadOnlyList<CleanPlate> CleanPlates { get; private set; } = Array.Empty<CleanPlate>();

    /// <summary>Raised (on the UI thread) when it's a good moment to capture another empty-room picture.</summary>
    public event Action<PlateLibrary.Reason>? CleanPlateSuggested;

    /// <summary>Set by the main window while it's in view.</summary>
    public bool CanSuggestCleanPlate { get; set; }

    private void LoadCleanPlates()
    {
        CleanPlates = _plates.LoadAll(Settings.ForegroundCameraId);
        _pipeline?.SetCleanPlates(CleanPlates);
        _suggestSince = -1;
    }

    /// <summary>
    /// Averages the foreground camera for a moment. The room must already be
    /// empty; the countdown is the caller's job. Nothing is saved until <see cref="SaveCleanPlate"/>.
    /// </summary>
    public async Task<CleanPlate> CaptureCleanPlateAsync(IProgress<double>? progress, CancellationToken ct)
    {
        if (Settings.ForegroundCameraId is null) throw new InvalidOperationException("Choose a main camera first.");
        if (CleanPlates.Count >= CleanPlateStore.MaxPerCamera)
            throw new InvalidOperationException($"This camera already has {CleanPlateStore.MaxPerCamera} empty-room pictures. Remove one first.");
        AcquirePreview(); // make sure the camera is running
        try
        {
            if (_pipeline is null) throw new InvalidOperationException("ffmpeg is needed to run the camera.");
            return await _pipeline.CaptureCleanPlateAsync(TimeSpan.FromSeconds(1.5), progress, ct);
        }
        finally { ReleasePreview(); }
    }

    public string SuggestCleanPlateName() => PlateLibrary.SuggestName(CleanPlates, DateTime.Now);

    public void SaveCleanPlate(CleanPlate plate)
    {
        var id = Settings.ForegroundCameraId ?? throw new InvalidOperationException("Choose a main camera first.");
        _plates.Save(id, plate);
        Log.Info($"Saved empty-room picture \"{plate.Name}\" for {Settings.FindCamera(id)?.Name}");
        if (Settings.CutoutMode == CutoutMode.AiOnly) { Settings.CutoutMode = CutoutMode.Automatic; ApplyEffects(); }
        Settings.CleanPlateSnoozeUntil = null;
        LoadCleanPlates();
        Changed();
    }

    public void DeleteCleanPlate(string plateId)
    {
        if (Settings.ForegroundCameraId is { } id) _plates.Delete(id, plateId);
        LoadCleanPlates();
        Changed();
    }

    public void RenameCleanPlate(string plateId, string name)
    {
        if (Settings.ForegroundCameraId is not { } id || string.IsNullOrWhiteSpace(name)) return;
        _plates.Rename(id, plateId, name.Trim());
        LoadCleanPlates();
        Changed();
    }

    /// <summary>"Not now": quiet until the time of day changes.</summary>
    public void SnoozeCleanPlateSuggestion()
    {
        Settings.CleanPlateSnoozeUntil = PlateLibrary.SnoozeEnd(DateTime.Now);
        Changed();
    }

    private long _suggestSince = -1;
    private PlateLibrary.Reason? _lastSuggestion;

    /// <summary>
    /// Called with each status update (about once a second). Suggests a capture
    /// only after the reason has held for a while, with the camera live, the
    /// window in view, and nothing suggested yet this time of day.
    /// </summary>
    private void ConsiderSuggestingCleanPlate(PipelineStatus st)
    {
        var s = Settings;
        // Never while a meeting app is using the camera. If we can't tell (OBS's driver),
        // only while the window is in view.
        bool quietTime = VirtualCameraInUse == false || (VirtualCameraInUse is null && CanSuggestCleanPlate);
        bool eligible = s.SuggestCleanPlates && s.BackgroundRemoval && quietTime
            && s.CutoutMode != CutoutMode.AiOnly && st.Foreground == SourceState.Live;
        var reason = eligible ? PlateLibrary.ShouldOffer(CleanPlates, DateTime.Now, st.RoomMismatch, s.CleanPlateSnoozeUntil) : null;
        if (reason is null || reason == _lastSuggestion) { if (reason is null) { _suggestSince = -1; _lastSuggestion = null; } return; }

        long now = Environment.TickCount64;
        if (_suggestSince < 0) { _suggestSince = now; return; }
        int holdMs = reason == PlateLibrary.Reason.FirstPicture ? 5_000 : 20_000;
        if (now - _suggestSince < holdMs) return;

        _lastSuggestion = reason;
        CleanPlateSuggested?.Invoke(reason.Value);
    }

    /// <summary>Backgrounds in shortcut order (⌃⌥1…9). The backup is ⌃⌥0 and isn't in this list.</summary>
    public IReadOnlyList<CameraDefinition> BackgroundCandidates =>
        Settings.Backgrounds.Where(c => !c.IsBackup).ToList();

    private async Task LoadFallbackAsync()
    {
        _fallbackLoad?.Cancel();
        var cts = _fallbackLoad = new CancellationTokenSource();
        var pipeline = _pipeline;
        if (pipeline is null) return;

        var path = Settings.BackupPath;
        if (string.IsNullOrEmpty(path) || FfmpegPath is null) { pipeline.SetFallback(null); return; }
        try
        {
            var frame = await FfmpegImageLoader.LoadAsync(FfmpegPath, path, pipeline.Width, pipeline.Height, cts.Token);
            if (!cts.IsCancellationRequested) pipeline.SetFallback(frame);
        }
        catch (Exception ex) when (!cts.IsCancellationRequested)
        {
            Log.Error($"Could not load the backup background '{path}': {ex.Message}");
            pipeline.SetFallback(null);
        }
    }

    // ---- Virtual camera -------------------------------------------------

    /// <summary>
    /// Whether an app (Zoom, Teams, a browser…) is taking frames from the virtual
    /// camera right now. Null when we can't tell: OBS's driver doesn't report it.
    /// </summary>
    public bool? VirtualCameraInUse { get; private set; } = false;

    /// <summary>The app using the virtual camera, when known (e.g. "Zoom Meetings").</summary>
    public string? VirtualCameraUser { get; private set; }

    public event Action? VirtualCameraUsageChanged;

    private int _userPid;

    private void UpdateVirtualCameraUsage()
    {
        bool? inUse;
        string? user = null;
        if (_vcam is null) inUse = false;
        else if (!_vcam.ReportsUsage) inUse = null;
        else
        {
            var c = _vcam.LastConsumer;
            inUse = c is { } x && x.Ago < TimeSpan.FromSeconds(3);
            if (inUse == true)
            {
                if (c!.Value.ProcessId != _userPid || VirtualCameraUser is null)
                {
                    _userPid = c.Value.ProcessId;
                    user = _userPid > 0 ? Platform.DescribeProcess(_userPid) : null;
                }
                else user = VirtualCameraUser;
            }
        }
        if (inUse == true) _lastWatchedTick = Environment.TickCount64;
        UpdateRunningSoon();
        if (inUse == VirtualCameraInUse && user == VirtualCameraUser) return;
        if (inUse == true && VirtualCameraInUse != true) Log.Info($"Virtual camera in use by {user ?? "an app"}");
        else if (inUse == false && VirtualCameraInUse == true) Log.Info("Virtual camera no longer in use");
        VirtualCameraInUse = inUse;
        VirtualCameraUser = user;
        if (inUse != true) _userPid = 0;
        VirtualCameraUsageChanged?.Invoke();
    }

    private void UpdateRunningSoon()
    {
        // Settings changes and stops rebuild the pipeline synchronously; don't re-enter that.
        if (_updating) return;
        _updating = true;
        try { UpdateRunning(); }
        catch (Exception ex) { Log.Error("Couldn't start or idle the pipeline: " + ex.Message); }
        finally { _updating = false; }
    }

    private bool _updating;

    /// <summary>Which camera the virtual camera will feed.</summary>
    public string VirtualCameraName => Platform.Camera.Name;

    /// <summary>The camera can't start until it's installed (one approval).</summary>
    public bool VirtualCameraNeedsDriver => Platform.Camera.NeedsInstall;

    /// <summary>Returns null on success, or a message explaining what is wrong.</summary>
    public string? StartVirtualCamera()
    {
        if (_vcam is not null) return null;
        if (!HasFfmpeg) return "ffmpeg was not found. Download LiveBackdrop again, or choose ffmpeg's location in LiveBackdrop's settings.";
        if (VirtualCameraNeedsDriver) return Platform.Camera.InstallHint;

        try
        {
            _vcam = Platform.Camera.Open(Settings.OutputWidth, Settings.OutputHeight, Settings.OutputFps);
        }
        catch (Exception ex)
        {
            Log.Error("Virtual camera failed to start: " + ex.Message);
            return ex.Message;
        }
        EnsurePipeline();
        _pipeline!.AddSink(_vcam);
        UpdateRunning();
        Log.Info($"Virtual camera started ({_vcam.Name})");
        VirtualCameraChanged?.Invoke(true);
        UpdateVirtualCameraUsage();
        return null;
    }

    public async Task<string?> InstallCameraDriverAsync()
    {
        var error = await Platform.Camera.InstallAsync();
        Log.Info(error is null ? "Camera driver installed" : "Camera driver install: " + error);
        return error;
    }

    public async Task<string?> UninstallCameraDriverAsync()
    {
        StopVirtualCamera();
        var error = await Platform.Camera.UninstallAsync();
        Log.Info(error is null ? "Camera driver removed" : "Camera driver removal: " + error);
        return error;
    }

    // ---- Wyze -----------------------------------------------------------

    /// <summary>Signs in and lists the account's cameras. Throws <see cref="WyzeException"/> with a readable message.</summary>
    public async Task<IReadOnlyList<WyzeCamera>> ListWyzeCamerasAsync(WyzeAccount account, CancellationToken ct = default)
    {
        var client = new WyzeCloudClient(Http, account.ApiId, Secrets.Unprotect(account.ProtectedApiKey ?? ""));
        var session = await client.LoginAsync(account.Email, Secrets.Unprotect(account.ProtectedPassword ?? ""), ct);
        return await client.GetCamerasAsync(session, ct);
    }

    /// <summary>Saves a Wyze camera, or updates its address. A new one gets <paramref name="role"/>; a saved one keeps its own.</summary>
    public CameraDefinition AddOrUpdateWyzeCamera(WyzeCamera cam, SourceRole role = SourceRole.Background)
    {
        var existing = Settings.Cameras.FirstOrDefault(c => c.Kind == CameraKind.Wyze && string.Equals(WyzeStreamUrl.Mac(c.Address), cam.Mac, StringComparison.OrdinalIgnoreCase));
        var def = existing ?? new CameraDefinition { Kind = CameraKind.Wyze, Name = cam.Nickname, Origin = "Wyze" };
        def.Address = cam.SavedAddress;
        // Gwell cameras have no key to keep: each stream gets a fresh sign-in from the Wyze account.
        def.ProtectedPassword = cam.CanStreamGwell ? null : Secrets.Protect(cam.Enr!);
        if (existing is null) { def.Role = role; Settings.Cameras.Add(def); }
        return def;
    }

    /// <summary>
    /// gwell-proxy asks for a Gwell sign-in each time it opens a camera. Signs in to
    /// Wyze once and reuses the session; if Wyze turns it down, signs in again once.
    /// </summary>
    private async Task<GwellCredential> MintGwellCredentialAsync(string deviceId, CancellationToken ct)
    {
        if (Settings.Wyze is not { IsComplete: true } account)
            throw new WyzeException("Sign in to your Wyze account again in LiveBackdrop.");
        var client = new WyzeCloudClient(Http, account.ApiId, Secrets.Unprotect(account.ProtectedApiKey ?? ""));
        for (int attempt = 0; ; attempt++)
        {
            WyzeSession session;
            await _wyzeSignIn.WaitAsync(ct);
            try { session = _wyzeSession ??= await client.LoginAsync(account.Email, Secrets.Unprotect(account.ProtectedPassword ?? ""), ct); }
            finally { _wyzeSignIn.Release(); }
            try { return await client.RegisterGwellUserAsync(session, deviceId, ct); }
            catch (WyzeException) when (attempt == 0)
            {
                _wyzeSession = null; // perhaps expired: sign in afresh and try once more
            }
        }
    }

    /// <summary>The Wyze account changed: forget its session and the sign-ins it gave.</summary>
    public void WyzeAccountChanged()
    {
        _wyzeSession = null;
        _gwell?.ForgetCredentials();
    }

    /// <summary>
    /// Cameras get new IP addresses from the router from time to time. On
    /// start-up, quietly re-read the account and update saved Wyze cameras.
    /// </summary>
    public async Task RefreshWyzeCamerasAsync()
    {
        if (Settings.Wyze is not { IsComplete: true } account) return;
        if (!Settings.Cameras.Any(c => c.Kind == CameraKind.Wyze)) return;
        try
        {
            var cams = await ListWyzeCamerasAsync(account);
            int updated = 0;
            foreach (var cam in cams.Where(c => c.CanStreamLocally))
            {
                var saved = Settings.Cameras.FirstOrDefault(c => c.Kind == CameraKind.Wyze && string.Equals(WyzeStreamUrl.Mac(c.Address), cam.Mac, StringComparison.OrdinalIgnoreCase));
                if (saved is null || saved.Address == cam.StreamUrlWithoutKey) continue;
                AddOrUpdateWyzeCamera(cam);
                updated++;
            }
            if (updated > 0)
            {
                Log.Info($"Updated {updated} Wyze camera address(es) from the account.");
                CamerasChanged();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Couldn't refresh Wyze cameras: " + ex.Message);
        }
    }

    public void StopVirtualCamera()
    {
        if (_vcam is null) return;
        _pipeline?.RemoveSink(_vcam);
        _vcam.Dispose();
        _vcam = null;
        UpdateVirtualCameraUsage();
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
        _recorder?.Cancel();
        StopVirtualCamera();
        _pipeline?.Dispose();
        _pipeline = null;
        AttachFrames();
        _go2rtc?.Dispose();
        _gwell?.Dispose();
        _saveTimer.Dispose();
        _usageTimer.Dispose();
    }
}
