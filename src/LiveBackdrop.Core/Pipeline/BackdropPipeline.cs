using System.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Core.Wyze;

namespace LiveBackdrop.Core.Pipeline;

/// <summary>
/// The engine: pulls the latest foreground and background frames, finds the
/// person, composites them over the (blurred, colour-corrected) live
/// background, and pushes the result to every sink at a steady frame rate.
/// </summary>
/// <remarks>
/// Threading: each source decodes on its own background task; one dedicated
/// render thread does segmentation and compositing. Segmentation runs on the
/// same frame that is composited, so the mask never lags the picture (no
/// "ghost" edges). Settings and camera switches are safe from any thread.
/// </remarks>
public sealed class BackdropPipeline : IDisposable
{
    private readonly int _w, _h, _fps;
    private readonly IFrameSourceFactory _sources;
    private readonly Func<ISegmenter>? _segmenterFactory;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly List<IFrameSink> _sinks = new();

    private ReconnectPolicy _policy;
    private ResilientFrameSource? _fg, _bg;
    private Frame? _fallback;
    private int _fallbackVersion;
    private volatile EffectSettings _effects = new();
    private volatile bool _resetSegmenter;
    private volatile bool _reloadSegmenter;

    private Thread? _thread;
    private volatile bool _running;
    private ISegmenter? _segmenter;
    private string _segmenterDescription = "Not loaded";
    private bool _segmenterFailed;

    private volatile CleanPlate[] _plates = Array.Empty<CleanPlate>();
    private int _platesVersion;
    private volatile CleanPlateState _plateState = CleanPlateState.Off;
    private volatile CutoutMethod _method = CutoutMethod.None;
    private volatile string? _activePlate;
    private double _roomMismatch = double.NaN; // written by the segmentation thread only

    private double _outFps, _segFps, _jitterMs, _worstLateMs;
    private BackgroundMode _bgMode = BackgroundMode.Static;

    /// <summary>Raised on the render thread after each composited frame (for previews). Copy what you need.</summary>
    public event Action<Frame>? FrameReady;

    /// <summary>Raised from background threads when source state changes, and about once a second while running.</summary>
    public event Action<PipelineStatus>? StatusChanged;

    public BackdropPipeline(int width, int height, int fps, IFrameSourceFactory sources, Func<ISegmenter>? segmenterFactory,
        ReconnectPolicy policy, ILogger? log = null)
    {
        _w = width & ~1;
        _h = height & ~1;
        _fps = Math.Clamp(fps, 1, 60);
        _sources = sources;
        _segmenterFactory = segmenterFactory;
        _policy = policy;
        _log = log ?? NullLogger.Instance;
    }

    /// <summary>
    /// Optional GPU for the render thread's effects (blur, colour, blending).
    /// Created on the render thread when it starts; any failure falls back to the CPU.
    /// </summary>
    public Func<IGpuEffects?>? GpuEffectsFactory { get; set; }

    private volatile string? _effectsDevice;

    /// <summary>Where the effects run: the GPU's name, or null for the CPU.</summary>
    public string? EffectsDevice => _effectsDevice;

    public int Width => _w;
    public int Height => _h;
    public int Fps => _fps;
    public bool IsRunning => _running;

    public EffectSettings Effects
    {
        get => _effects;
        set => _effects = value ?? new EffectSettings();
    }

    public CameraDefinition? ForegroundCamera { get; private set; }
    public CameraDefinition? BackgroundCamera { get; private set; }

    public void SetReconnectPolicy(ReconnectPolicy policy)
    {
        _policy = policy;
        // Recreate sources so the new policy takes effect.
        SetForeground(ForegroundCamera, force: true);
        SetBackground(BackgroundCamera, force: true);
    }

    public void SetForeground(CameraDefinition? camera, bool force = false)
    {
        ResilientFrameSource? old;
        lock (_gate)
        {
            if (!force && SameCamera(ForegroundCamera, camera)) return;
            old = _fg;
            ForegroundCamera = camera?.Clone();
            _fg = camera is null ? null : CreateSource("Foreground", camera);
            _resetSegmenter = true;
            if (_running) _fg?.Start();
        }
        Retire(old);
        PublishStatus();
    }

    private ResilientFrameSource? _daylight;
    private string? _daylightPath;
    private readonly NightDetector _night = new();
    internal NightDetector Night => _night;
    internal int NightCheckIntervalMs { get; set; } = 1000;
    private volatile bool _showingDaylight;

    /// <summary>Raised on the render thread for each new live background frame (copy it if you keep it).</summary>
    public event Action<Frame, NightDetector>? LiveBackgroundFrame;

    /// <summary>True while a daytime recording is shown because the live background is at night.</summary>
    public bool ShowingDaylight => _showingDaylight;

    /// <summary>
    /// A recording of the background camera in daylight, looped instead of the
    /// live picture while it shows night (see <see cref="NightDetector"/>). Null = none.
    /// </summary>
    public void SetDaylightLoop(string? videoPath)
    {
        ResilientFrameSource? old;
        lock (_gate)
        {
            if (_daylightPath == videoPath) return;
            old = _daylight;
            _daylightPath = videoPath;
            _daylight = videoPath is null ? null
                : CreateSource("Daylight", new CameraDefinition { Id = "daylight", Name = "Daylight recording", Kind = CameraKind.File, Address = videoPath });
            if (_running) _daylight?.Start();
        }
        Retire(old);
    }

    private volatile AwayMode _away;
    private Frame? _awayCard;

    /// <summary>"Be right back": hide you behind a card over the background, or freeze the picture.</summary>
    public AwayMode Away => _away;

    /// <param name="card">For <see cref="AwayMode.Card"/>: a frame-sized BGRA image with alpha, drawn over the background.</param>
    public void SetAway(AwayMode mode, Frame? card = null)
    {
        lock (_gate) _awayCard = card is not null && card.Width == _w && card.Height == _h ? card.Clone() : null;
        _away = mode;
        _log.Info(mode switch { AwayMode.Off => "Back", AwayMode.Hidden => "Hide me: only the background", _ => $"Be right back ({mode})" });
        PublishStatus();
    }

    /// <summary>Switch the live background. Null = use the fallback image only.</summary>
    public void SetBackground(CameraDefinition? camera, bool force = false)
    {
        ResilientFrameSource? old;
        lock (_gate)
        {
            if (!force && SameCamera(BackgroundCamera, camera)) return;
            old = _bg;
            BackgroundCamera = camera?.Clone();
            _bg = camera is null ? null : CreateSource("Background", camera);
            if (_running) _bg?.Start();
            _night.Reset();
        }
        Retire(old);
        PublishStatus();
    }

    /// <summary>The image shown when there is no live background. Must match the output size; null = built-in gradient.</summary>
    public void SetFallback(Frame? image)
    {
        if (image is not null && (image.Width != _w || image.Height != _h))
            throw new ArgumentException($"Fallback must be {_w}x{_h}.", nameof(image));
        lock (_gate)
        {
            _fallback = image?.Clone();
            _fallbackVersion++;
        }
    }

    /// <summary>
    /// The saved empty-room pictures for the current foreground camera (any
    /// number; empty for none). The best match is picked automatically. They're
    /// rescaled to the output size if needed.
    /// </summary>
    public void SetCleanPlates(IEnumerable<CleanPlate> plates)
    {
        _plates = plates.Select(p => p.ResizedTo(_w, _h)).ToArray();
        Interlocked.Increment(ref _platesVersion);
        if (_plates.Length == 0) { _plateState = CleanPlateState.Off; _activePlate = null; }
        PublishStatus();
    }

    public bool HasCleanPlate => _plates.Length > 0;

    /// <summary>
    /// Averages the foreground camera for <paramref name="duration"/> into an
    /// empty-room image. The pipeline must be running and the room empty.
    /// </summary>
    public async Task<CleanPlate> CaptureCleanPlateAsync(TimeSpan duration, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!_running) throw new InvalidOperationException("Start the preview first.");
        ResilientFrameSource? fg;
        lock (_gate) fg = _fg;
        if (fg is null) throw new InvalidOperationException("Choose a foreground camera first.");

        var builder = new CleanPlateBuilder(_w, _h);
        var frame = new Frame(_w, _h);
        long seq = 0;
        var clock = Stopwatch.StartNew();
        var giveUp = duration + TimeSpan.FromSeconds(5);
        while (clock.Elapsed < duration || builder.Count < 8)
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Elapsed > giveUp) throw new TimeoutException("The camera isn't sending pictures. Check that it's connected.");
            ResilientFrameSource? now;
            lock (_gate) now = _fg;
            if (!ReferenceEquals(now, fg)) throw new InvalidOperationException("The foreground camera changed during capture.");
            if (fg.TryCopyLatest(frame, ref seq))
            {
                await Task.Run(() => builder.Add(frame), ct).ConfigureAwait(false);
                progress?.Report(Math.Min(1, clock.Elapsed / duration));
            }
            else await Task.Delay(10, ct).ConfigureAwait(false);
        }
        progress?.Report(1);
        return builder.Build();
    }

    /// <summary>Discard the current segmenter and create a new one on the next frame (e.g. after the model was downloaded).</summary>
    public void ReloadSegmenter() => _reloadSegmenter = true;

    public void AddSink(IFrameSink sink) { lock (_sinks) _sinks.Add(sink); }
    public bool RemoveSink(IFrameSink sink) { lock (_sinks) return _sinks.Remove(sink); }

    public void Start()
    {
        if (_running) return;
        _running = true;
        lock (_gate)
        {
            _fg?.Start();
            _bg?.Start();
            _daylight?.Start();
        }
        _thread = new Thread(RenderLoop) { IsBackground = true, Name = "LiveBackdrop render", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _segThread = new Thread(SegmentationLoop) { IsBackground = true, Name = "LiveBackdrop segmentation" };
        _segThread.Start();
        _log.Info($"Pipeline started at {_w}x{_h}@{_fps}");
    }

    /// <summary>Frees the AI model kept by <c>Stop(keepModel: true)</c>.</summary>
    public void UnloadModel()
    {
        if (_running) return;
        _segmenter?.Dispose();
        _segmenter = null;
        _segmenterFailed = false;
    }

    /// <param name="keepModel">Keep the AI model loaded so the next Start() is quick (used when idling).</param>
    public void Stop(bool keepModel = false)
    {
        if (!_running) return;
        _running = false;
        _segWake.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _segThread?.Join(TimeSpan.FromSeconds(10)); // may be mid-inference
        _thread = _segThread = null;
        lock (_slotGate) _published = null;
        ResilientFrameSource? fg, bg, old = null;
        lock (_gate)
        {
            fg = _fg; bg = _bg;
            // Keep the definitions, drop the running sources; Start() recreates them.
            _fg = ForegroundCamera is null ? null : CreateSource("Foreground", ForegroundCamera);
            _bg = BackgroundCamera is null ? null : CreateSource("Background", BackgroundCamera);
            if (_daylight is not null) { old = _daylight; _daylight = CreateSource("Daylight", new CameraDefinition { Id = "daylight", Name = "Daylight recording", Kind = CameraKind.File, Address = _daylightPath! }); }
        }
        old?.Dispose();
        fg?.Dispose();
        bg?.Dispose();
        if (keepModel) _segmenter?.Reset();
        else
        {
            _segmenter?.Dispose();
            _segmenter = null;
            _segmenterFailed = false;
        }
        _log.Info(keepModel ? "Pipeline idle" : "Pipeline stopped");
        PublishStatus();
    }

    public PipelineStatus Status
    {
        get
        {
            ResilientFrameSource? fg, bg;
            lock (_gate) { fg = _fg; bg = _bg; }
            return new PipelineStatus(
                _running,
                fg?.State ?? SourceState.Idle, fg?.LastError,
                bg?.State, bg?.LastError,
                _bgMode, _outFps, _segFps, _segmenterDescription, _plateState, _method, _activePlate,
                double.IsNaN(Volatile.Read(ref _roomMismatch)) ? null : Volatile.Read(ref _roomMismatch),
                _effectsDevice,
                _showingDaylight,
                _away,
                _jitterMs,
                _worstLateMs);
        }
    }

    // ---------------------------------------------------------------------

    /// <summary>
    /// Gwell cameras take 10–30 seconds to show a first picture (the sign-in with the
    /// camera, then waiting for a key frame), so give them a minute before retrying.
    /// </summary>
    private ReconnectPolicy PolicyFor(CameraDefinition cam) =>
        cam.Kind == CameraKind.Wyze && GwellStreamUrl.IsGwell(cam.Address) && _policy.FirstFrame < GwellFirstFrame
            ? _policy with { FirstFrameTimeout = GwellFirstFrame }
            : _policy;

    private static readonly TimeSpan GwellFirstFrame = TimeSpan.FromSeconds(120); // long enough for gwell-proxy's second try

    private ResilientFrameSource CreateSource(string role, CameraDefinition cam)
    {
        var target = new DecodeTarget(_w, _h, _fps);
        var src = new ResilientFrameSource($"{role}: {cam.Name}", _w, _h, () => _sources.Create(cam, target), PolicyFor(cam), _log);
        src.StateChanged += (_, _) => PublishStatus();
        return src;
    }

    private static bool SameCamera(CameraDefinition? a, CameraDefinition? b) =>
        a is null ? b is null : b is not null && a.Id == b.Id && a.Address == b.Address && a.Kind == b.Kind
            && a.Username == b.Username && a.ProtectedPassword == b.ProtectedPassword && a.RtspOverTcp == b.RtspOverTcp;

    private static void Retire(ResilientFrameSource? s)
    {
        if (s is not null) Task.Run(s.Dispose); // Stop() waits for ffmpeg to exit; never block the caller (often the UI)
    }

    private void PublishStatus()
    {
        try { StatusChanged?.Invoke(Status); }
        catch (Exception ex) { _log.Error("Status handler failed: " + ex.Message); }
    }

    /// <summary>
    /// The latest processed foreground: the (mirrored, colour-corrected) camera
    /// frame and the person mask computed from that same frame. Produced by the
    /// segmentation thread, consumed by the render thread.
    /// </summary>
    private sealed class ForegroundSlot
    {
        public readonly Frame Frame;
        public readonly AlphaMask Mask;
        public bool HasMask;
        public long Sequence;
        public ForegroundSlot(int w, int h) { Frame = new Frame(w, h); Mask = new AlphaMask(w, h); }
    }

    private ForegroundSlot? _published;          // guarded by _slotGate
    private readonly object _slotGate = new();
    private Thread? _segThread;
    private readonly AutoResetEvent _segWake = new(false);

    /// <summary>
    /// Segmentation thread: takes each new camera frame, finds the person and
    /// publishes frame + mask as a matched pair. It runs as fast as the model
    /// allows; when that is slower than the output rate, the render thread
    /// keeps the virtual camera at full frame rate (and the live background
    /// moving) by re-blending the latest pair.
    /// </summary>
    private void SegmentationLoop()
    {
        var raw = new Frame(_w, _h);
        var work = new ForegroundSlot(_w, _h);
        var refiner = new MaskRefiner();
        var guard = new SubjectGuard();
        var keyer = new PlateKeyer();
        var diff = new AlphaMask(_w, _h);
        var lastCutout = new AlphaMask(_w, _h);
        bool haveLastCutout = false;
        var controller = new CutoutController();
        int platesVersion = -1;
        CleanPlate? plate = null;
        long lastMatchCheck = long.MinValue / 2, lastAiRun = long.MinValue / 2;
        ResilientFrameSource? lastFg = null;
        long fgSeq = 0, produced = 0;

        while (_running)
        {
            try
            {
                ResilientFrameSource? fg;
                lock (_gate) fg = _fg;
                if (!ReferenceEquals(fg, lastFg))
                {
                    lastFg = fg; fgSeq = 0; refiner.Reset(); keyer.Reset(); controller.Reset(); haveLastCutout = false;
                    lock (_slotGate) _published = null;
                }

                if (fg is null || !fg.TryCopyLatest(raw, ref fgSeq))
                {
                    _segWake.WaitOne(5);
                    continue;
                }

                var fx = _effects;
                raw.CopyTo(work.Frame);
                if (fx.Mirror) Compositor.MirrorHorizontally(work.Frame);

                if (_resetSegmenter) { _resetSegmenter = false; _segmenter?.Reset(); refiner.Reset(); }

                work.HasMask = false;
                if (fx.BackgroundRemoval)
                {
                    var segmenter = EnsureSegmenter();
                    bool aiAvailable = segmenter is not PassThroughSegmenter;
                    long now = Environment.TickCount64;

                    // Which saved empty-room picture fits best, and how well? About once a second.
                    var plates = _plates;
                    int version = Volatile.Read(ref _platesVersion);
                    if (version != platesVersion)
                    {
                        platesVersion = version; plate = null; controller.Reset(); keyer.Reset();
                        lastMatchCheck = long.MinValue / 2;
                    }
                    bool platesInUse = plates.Length > 0 && fx.CutoutMode != CutoutMode.AiOnly;
                    if (platesInUse && now - lastMatchCheck >= 1000)
                    {
                        lastMatchCheck = now;
                        var best = PickPlate(raw, plates, plate, haveLastCutout ? lastCutout : null, fx, out double mismatch);
                        if (!ReferenceEquals(best, plate))
                        {
                            plate = best; keyer.Reset(); _activePlate = best.Name;
                            _log.Info($"Empty room: using \"{best.Name}\"");
                            PublishStatus();
                        }
                        if (!double.IsNaN(mismatch))
                        {
                            double prev = _roomMismatch;
                            Volatile.Write(ref _roomMismatch, double.IsNaN(prev) ? mismatch : prev * 0.6 + mismatch * 0.4);
                        }
                        controller.ReportMatch(now, mismatch);
                    }
                    if (plates.Length == 0) { plate = null; Volatile.Write(ref _roomMismatch, double.NaN); }

                    var plan = controller.Next(now, fx.CutoutMode, plate is not null, aiAvailable);
                    if (plan.RunAi)
                    {
                        if (now - lastAiRun > 1000) segmenter.Reset(); // its frame-to-frame memory is stale
                        segmenter.Segment(work.Frame, work.Mask);
                        lastAiRun = now;
                    }
                    if (plan.UsePlate && plate is not null)
                    {
                        keyer.ComputeDifference(raw, plate, diff, fx.CleanPlateTolerance); // camera orientation
                        if (fx.Mirror) diff.MirrorHorizontally();                         // match the AI mask
                        if (plan.RunAi && aiAvailable)
                        {
                            if (plan.Measure) controller.ReportAgreement(PlateMatcher.Agreement(work.Mask, diff));
                            keyer.Fuse(work.Mask, diff, fx.CleanPlateStrength, aiAvailable: true);
                        }
                        else diff.CopyTo(work.Mask);
                    }
                    UpdateCutoutStatus(controller, platesInUse);

                    if (fx.HideOthers) guard.Apply(work.Mask, now);
                    int feather = fx.MaskFeather <= 0 ? 0 : Math.Max(1, fx.MaskFeather * _h / 720);
                    refiner.Refine(work.Mask, fx.MaskSmoothing, feather);
                    work.Mask.CopyTo(lastCutout);
                    haveLastCutout = true;
                    work.HasMask = true;
                    Interlocked.Increment(ref _segCount);
                }
                else if (_method != CutoutMethod.None) { _method = CutoutMethod.None; PublishStatus(); }
                _fgColor.Apply(work.Frame, fx.Fg);
                work.Sequence = ++produced;

                // Swap the finished pair in; reuse the previous one as our next work buffer.
                lock (_slotGate) (work, _published) = (_published ?? new ForegroundSlot(_w, _h), work);
            }
            catch (Exception ex)
            {
                _log.Error("Segmentation error: " + ex);
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>
    /// The best-matching saved picture. Sticks with the current one unless
    /// another is clearly better, so it doesn't flip-flop.
    /// </summary>
    private static CleanPlate PickPlate(Frame raw, CleanPlate[] plates, CleanPlate? current, AlphaMask? cutout, EffectSettings fx, out double bestMismatch)
    {
        CleanPlate best = current is not null && plates.Contains(current) ? current : plates[0];
        double bestScore = double.MaxValue, currentScore = double.NaN;
        foreach (var p in plates)
        {
            double score = PlateMatcher.Score(raw, p, cutout, fx.Mirror, fx.CleanPlateTolerance);
            if (double.IsNaN(score)) continue;
            if (ReferenceEquals(p, current)) currentScore = score;
            if (score < bestScore) { bestScore = score; best = p; }
        }
        if (bestScore == double.MaxValue) { bestMismatch = double.NaN; return current ?? plates[0]; }
        if (current is not null && !double.IsNaN(currentScore) && currentScore - bestScore < 0.03)
        {
            bestMismatch = currentScore;
            return current;
        }
        bestMismatch = bestScore;
        return best;
    }

    private void UpdateCutoutStatus(CutoutController controller, bool platesInUse)
    {
        var state = !platesInUse ? CleanPlateState.Off
            : controller.RoomMatches ? CleanPlateState.Active : CleanPlateState.LooksOutdated;
        var method = controller.Method;
        if (state != _plateState || method != _method)
        {
            _plateState = state;
            _method = method;
            PublishStatus();
        }
    }

    private readonly ColorCorrector _fgColor = new();
    private int _segCount;

    private void RenderLoop()
    {
        var bgRaw = new Frame(_w, _h);
        var bgPrepared = new Frame(_w, _h);
        var output = new Frame(_w, _h);
        // When only NV12 sinks are listening, the GPU converts the blend and the BGRA frame never comes back.
        var nv12 = new byte[Nv12Converter.BufferSize(_w, _h)];
        bool nv12Valid = false;   // nv12 holds the current picture
        bool outputStale = false; // output (BGRA) is behind the GPU's last blend
        var fgFrame = new Frame(_w, _h);
        var fgMask = new AlphaMask(_w, _h);
        bool fgHasMask = false, haveFg = false;
        long fgSlotSeq = 0;
        var compositor = new Compositor();
        var relighter = new Relighter();
        var parallax = new Parallax();
        var gains = ChannelGains.One;
        var defaultBackdrop = Frame.CreateDefaultBackdrop(_w, _h);
        IGpuEffects? gpu = null;
        try { gpu = GpuEffectsFactory?.Invoke(); }
        catch (Exception ex) { _log.Warn("GPU effects unavailable: " + ex.Message); }
        _effectsDevice = gpu?.Name;
        void DropGpu(Exception ex)
        {
            _log.Warn($"GPU effects failed, continuing on the CPU: {ex.Message}");
            try { gpu?.Dispose(); } catch { }
            gpu = null;
            _effectsDevice = null;
            PublishStatus();
        }

        long bgSeq = 0, daySeq = 0, lastNightCheck = 0;
        var dayRaw = new Frame(_w, _h);
        var frozen = new Frame(_w, _h);
        var lastAway = AwayMode.Off;
        bool lastShownAway = false;
        bool haveDay = false;
        ResilientFrameSource? lastFg = null, lastBg = null, lastDay = null;
        bool haveBgRaw = false;
        // Prepared-background cache key: only re-blur when the input or settings change.
        (long seq, BackgroundMode mode, int fallbackVer, int blur, ColorAdjustment color, (float, float, float, float) crop)? bgKey = null;

        var clock = Stopwatch.StartNew();
        double interval = 1000.0 / _fps;
        double next = 0;
        int frames = 0;
        long statsStart = clock.ElapsedMilliseconds;
        using var sleeper = new PreciseSleeper();
        var timing = new FrameTiming(interval);
        _log.Info(sleeper.IsPrecise ? "Frame pacing: high-resolution timer" : "Frame pacing: standard timer");

        while (_running)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (now < next)
            {
                double wait = next - now;
                // Sleep most of the way, then spin the last fraction of a millisecond.
                if (wait > 1.2) sleeper.Sleep(wait - (sleeper.IsPrecise ? 0.6 : 1.0)); else Thread.SpinWait(50);
                continue;
            }
            next = Math.Max(next + interval, now - interval); // don't try to "catch up" after a hiccup
            timing.Tick(now);

            try
            {
                var fx = _effects;
                ResilientFrameSource? fg, bg;
                Frame? fallback;
                int fallbackVer;
                lock (_gate) { fg = _fg; bg = _bg; fallback = _fallback; fallbackVer = _fallbackVersion; }

                if (!ReferenceEquals(fg, lastFg)) { lastFg = fg; haveFg = false; fgSlotSeq = 0; }
                if (!ReferenceEquals(bg, lastBg)) { lastBg = bg; bgSeq = 0; haveBgRaw = false; }

                // ---- Background -----------------------------------------
                BackgroundMode mode;
                bool newBgFrame = false;
                if (bg is not null && bg.TryCopyLatest(bgRaw, ref bgSeq)) { haveBgRaw = true; newBgFrame = true; }
                if (bg is not null && haveBgRaw && bg.HasFreshFrame) mode = BackgroundMode.Live;
                else mode = bg is null ? BackgroundMode.Static : BackgroundMode.Fallback;

                // Always daylight: watch the live picture for night, and swap in the recording.
                if (mode == BackgroundMode.Live && newBgFrame)
                {
                    long nowMs = Environment.TickCount64;
                    if (nowMs - lastNightCheck >= NightCheckIntervalMs)
                    {
                        lastNightCheck = nowMs;
                        if (_night.Observe(bgRaw)) _log.Info(_night.IsNight ? "Background camera shows night" : "Background camera shows day");
                    }
                    try { LiveBackgroundFrame?.Invoke(bgRaw, _night); }
                    catch (Exception ex) { _log.Error("Background frame handler failed: " + ex.Message); }
                }
                ResilientFrameSource? day;
                lock (_gate) day = _daylight;
                if (!ReferenceEquals(day, lastDay)) { lastDay = day; daySeq = 0; haveDay = false; }
                bool useDay = mode == BackgroundMode.Live && fx.AlwaysDaylight && _night.IsNight && day is not null;
                if (useDay && day!.TryCopyLatest(dayRaw, ref daySeq)) haveDay = true;
                useDay = useDay && haveDay && day!.HasFreshFrame;
                if (useDay != _showingDaylight)
                {
                    _showingDaylight = useDay;
                    _log.Info(useDay ? "Showing the daylight recording" : "Showing the live background");
                    PublishStatus();
                }

                if (mode != _bgMode)
                {
                    _bgMode = mode;
                    _log.Info($"Background: {mode}");
                    PublishStatus();
                }

                // Window depth: follow the head in the latest cut-out we have.
                if (fx.ParallaxStrength > 0 && fx.BackgroundRemoval && fgHasMask && haveFg) parallax.Update(fgMask, fx.ParallaxStrength);
                else if (parallax.Crop != (0f, 0f, 1f, 1f)) parallax.Reset();

                var key = (useDay ? -2 - daySeq : mode == BackgroundMode.Live ? bgSeq : -1, mode, fallbackVer, fx.BlurPercent, fx.Bg, parallax.Crop);
                bool bgChanged = bgKey != key;
                if (bgChanged)
                {
                    var bgSource = useDay ? dayRaw : mode == BackgroundMode.Live ? bgRaw : fallback ?? defaultBackdrop;
                    Parallax.Render(bgSource, parallax.Crop, bgPrepared);
                    bool done = false;
                    if (gpu is not null)
                    {
                        try { gpu.PrepareBackground(bgPrepared, fx.BlurPercent, fx.Bg); done = true; }
                        catch (Exception ex) { DropGpu(ex); Parallax.Render(bgSource, parallax.Crop, bgPrepared); }
                    }
                    if (!done) compositor.PrepareBackground(bgPrepared, fx.BlurPercent, fx.Bg);
                    bgKey = key;
                }

                // ---- Foreground (from the segmentation thread) -----------
                bool newFg = false;
                lock (_slotGate)
                {
                    var slot = _published;
                    if (slot is not null && slot.Sequence != fgSlotSeq)
                    {
                        slot.Frame.CopyTo(fgFrame);
                        if (slot.HasMask) slot.Mask.CopyTo(fgMask);
                        fgHasMask = slot.HasMask;
                        fgSlotSeq = slot.Sequence;
                        haveFg = newFg = true;
                    }
                }

                bool fgAlive = haveFg && fg is not null && fg.HasFreshFrame;

                // Light you like the scene behind you (eased, so it follows slowly).
                if (fx.RelightStrength <= 0 || !fx.BackgroundRemoval) { if (!gains.IsOne) { relighter.Reset(); gains = ChannelGains.One; } }
                else if (newFg && fgHasMask) gains = relighter.Update(fgFrame, fgMask, bgPrepared, fx.RelightStrength);

                var away = _away;
                IFrameSink[] sinks;
                lock (_sinks) sinks = _sinks.ToArray();
                bool needBgra = away != AwayMode.Off || FrameReady is not null || sinks.Any(s => s is not INv12Sink);
                if (away == AwayMode.Off && (newFg || bgChanged || !fgAlive || lastShownAway || (outputStale && gpu is null)))
                {
                    nv12Valid = false;
                    outputStale = false;
                    if (!fgAlive) bgPrepared.CopyTo(output);
                    else if (fx.BackgroundRemoval && fgHasMask)
                    {
                        bool done = false;
                        if (gpu is not null)
                        {
                            try
                            {
                                if (!needBgra && gpu.SupportsNv12)
                                {
                                    gpu.Blend(fgFrame, fgMask, null, gains);
                                    gpu.ToNv12(nv12);
                                    nv12Valid = outputStale = true;
                                }
                                else gpu.Blend(fgFrame, fgMask, output, gains);
                                done = true;
                            }
                            catch (Exception ex) { DropGpu(ex); nv12Valid = outputStale = false; }
                        }
                        if (!done) Compositor.Blend(fgFrame, bgPrepared, fgMask, output, gains);
                    }
                    else fgFrame.CopyTo(output);
                }
                // Something wants the BGRA frame after a GPU-only blend (the window opened, or "be right back").
                if (needBgra && outputStale && gpu is not null)
                {
                    try { gpu.ReadResult(output); outputStale = false; }
                    catch (Exception ex) { DropGpu(ex); }
                }
                if (away != AwayMode.Off) nv12Valid = false;
                // Be right back.
                if (away != lastAway)
                {
                    if (away == AwayMode.Frozen) output.CopyTo(frozen);
                    lastAway = away;
                }
                if (away == AwayMode.Frozen) frozen.CopyTo(output);
                else if (away is AwayMode.Card or AwayMode.Hidden)
                {
                    Frame? card = null;
                    if (away == AwayMode.Card) lock (_gate) card = _awayCard;
                    bgPrepared.CopyTo(output);
                    if (card is not null) Compositor.Overlay(card, output);
                }
                lastShownAway = away != AwayMode.Off;
                if (lastShownAway) outputStale = false; // the away picture was just drawn into output
                output.TimestampMs = Environment.TickCount64;

                foreach (var s in sinks)
                {
                    try
                    {
                        if (nv12Valid && s is INv12Sink n) n.WriteNv12(nv12, _w, _h);
                        else if (!outputStale) s.Write(output);
                    }
                    catch (Exception ex) { _log.Error($"Sink '{s.Name}' failed: {ex.Message}"); }
                }
                if (!outputStale) FrameReady?.Invoke(output);
                frames++;
            }
            catch (Exception ex)
            {
                // A bad frame must never kill the render thread.
                _log.Error("Render error: " + ex);
                Thread.Sleep(100);
            }

            long elapsed = clock.ElapsedMilliseconds - statsStart;
            if (elapsed >= 1000)
            {
                _outFps = frames * 1000.0 / elapsed;
                (_jitterMs, _worstLateMs) = timing.Take();
                _segFps = Interlocked.Exchange(ref _segCount, 0) * 1000.0 / elapsed;
                frames = 0;
                statsStart = clock.ElapsedMilliseconds;
                PublishStatus();
            }
        }
        try { gpu?.Dispose(); } catch { }
        _effectsDevice = null;
    }

    private ISegmenter EnsureSegmenter()
    {
        if (_reloadSegmenter)
        {
            _reloadSegmenter = false;
            _segmenter?.Dispose();
            _segmenter = null;
            _segmenterFailed = false;
        }
        if (_segmenter is not null) return _segmenter;
        if (_segmenterFailed || _segmenterFactory is null)
            return _segmenter = new PassThroughSegmenter();
        try
        {
            _segmenter = _segmenterFactory();
            _segmenterDescription = _segmenter.Description;
        }
        catch (Exception ex)
        {
            _segmenterFailed = true;
            _segmenterDescription = "Unavailable: " + ex.Message;
            _log.Error("Could not load the segmentation model: " + ex.Message);
            _segmenter = new PassThroughSegmenter();
        }
        PublishStatus();
        return _segmenter;
    }

    public void Dispose()
    {
        Stop();
        lock (_gate)
        {
            _fg?.Dispose(); _bg?.Dispose(); _daylight?.Dispose();
            _fg = _bg = null;
        }
        IFrameSink[] sinks;
        lock (_sinks) { sinks = _sinks.ToArray(); _sinks.Clear(); }
        foreach (var s in sinks) s.Dispose();
    }
}
