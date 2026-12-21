using System.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;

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

    private Thread? _thread;
    private volatile bool _running;
    private ISegmenter? _segmenter;
    private string _segmenterDescription = "Not loaded";
    private bool _segmenterFailed;

    private double _outFps, _segFps;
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
        }
        _thread = new Thread(RenderLoop) { IsBackground = true, Name = "LiveBackdrop render", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _log.Info($"Pipeline started at {_w}x{_h}@{_fps}");
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _thread?.Join(TimeSpan.FromSeconds(5));
        _thread = null;
        ResilientFrameSource? fg, bg;
        lock (_gate)
        {
            fg = _fg; bg = _bg;
            // Keep the definitions, drop the running sources; Start() recreates them.
            _fg = ForegroundCamera is null ? null : CreateSource("Foreground", ForegroundCamera);
            _bg = BackgroundCamera is null ? null : CreateSource("Background", BackgroundCamera);
        }
        fg?.Dispose();
        bg?.Dispose();
        _segmenter?.Dispose();
        _segmenter = null;
        _segmenterFailed = false;
        _log.Info("Pipeline stopped");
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
                _bgMode, _outFps, _segFps, _segmenterDescription);
        }
    }

    // ---------------------------------------------------------------------

    private ResilientFrameSource CreateSource(string role, CameraDefinition cam)
    {
        var target = new DecodeTarget(_w, _h, _fps);
        var src = new ResilientFrameSource($"{role}: {cam.Name}", _w, _h, () => _sources.Create(cam, target), _policy, _log);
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

    private void RenderLoop()
    {
        var fgRaw = new Frame(_w, _h);
        var fgWork = new Frame(_w, _h);
        var bgRaw = new Frame(_w, _h);
        var bgPrepared = new Frame(_w, _h);
        var output = new Frame(_w, _h);
        var mask = new AlphaMask(_w, _h);
        var compositor = new Compositor();
        var refiner = new MaskRefiner();
        var defaultBackdrop = Frame.CreateDefaultBackdrop(_w, _h);

        long fgSeq = 0, bgSeq = 0;
        ResilientFrameSource? lastFg = null, lastBg = null;
        bool haveFg = false, haveBgRaw = false, haveMask = false;
        // Prepared-background cache key: only re-blur when the input or settings change.
        (long seq, BackgroundMode mode, int fallbackVer, int blur, ColorAdjustment color)? bgKey = null;

        var clock = Stopwatch.StartNew();
        double interval = 1000.0 / _fps;
        double next = 0;
        int frames = 0, segs = 0;
        long statsStart = clock.ElapsedMilliseconds;

        while (_running)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            if (now < next)
            {
                int sleep = (int)(next - now);
                if (sleep > 1) Thread.Sleep(sleep - 1); else Thread.Yield();
                continue;
            }
            next = Math.Max(next + interval, now - interval); // don't try to "catch up" after a hiccup

            try
            {
                var fx = _effects;
                ResilientFrameSource? fg, bg;
                Frame? fallback;
                int fallbackVer;
                lock (_gate) { fg = _fg; bg = _bg; fallback = _fallback; fallbackVer = _fallbackVersion; }

                if (!ReferenceEquals(fg, lastFg)) { lastFg = fg; fgSeq = 0; haveFg = false; haveMask = false; refiner.Reset(); }
                if (!ReferenceEquals(bg, lastBg)) { lastBg = bg; bgSeq = 0; haveBgRaw = false; }

                // ---- Background -----------------------------------------
                BackgroundMode mode;
                if (bg is not null && bg.TryCopyLatest(bgRaw, ref bgSeq)) haveBgRaw = true;
                if (bg is not null && haveBgRaw && bg.HasFreshFrame) mode = BackgroundMode.Live;
                else mode = bg is null ? BackgroundMode.Static : BackgroundMode.Fallback;

                if (mode != _bgMode)
                {
                    _bgMode = mode;
                    _log.Info($"Background: {mode}");
                    PublishStatus();
                }

                var key = (mode == BackgroundMode.Live ? bgSeq : -1, mode, fallbackVer, fx.BlurPercent, fx.Bg);
                bool bgChanged = bgKey != key;
                if (bgChanged)
                {
                    (mode == BackgroundMode.Live ? bgRaw : fallback ?? defaultBackdrop).CopyTo(bgPrepared);
                    compositor.PrepareBackground(bgPrepared, fx.BlurPercent, fx.Bg);
                    bgKey = key;
                }

                // ---- Foreground -----------------------------------------
                bool newFg = fg is not null && fg.TryCopyLatest(fgRaw, ref fgSeq);
                if (newFg)
                {
                    haveFg = true;
                    fgRaw.CopyTo(fgWork);
                    if (fx.Mirror) Compositor.MirrorHorizontally(fgWork);

                    if (_resetSegmenter) { _resetSegmenter = false; _segmenter?.Reset(); refiner.Reset(); }

                    if (fx.BackgroundRemoval)
                    {
                        var seg = EnsureSegmenter();
                        seg.Segment(fgWork, mask);
                        int feather = fx.MaskFeather <= 0 ? 0 : Math.Max(1, fx.MaskFeather * _h / 720);
                        refiner.Refine(mask, fx.MaskSmoothing, feather);
                        haveMask = true;
                        segs++;
                    }
                    compositor.PrepareForeground(fgWork, fx.Fg);
                }

                bool fgAlive = haveFg && fg is not null && fg.HasFreshFrame;

                if (newFg || bgChanged || !fgAlive)
                {
                    if (!fgAlive) bgPrepared.CopyTo(output);
                    else if (fx.BackgroundRemoval && haveMask) Compositor.Blend(fgWork, bgPrepared, mask, output);
                    else fgWork.CopyTo(output);
                }
                output.TimestampMs = Environment.TickCount64;

                IFrameSink[] sinks;
                lock (_sinks) sinks = _sinks.ToArray();
                foreach (var s in sinks)
                {
                    try { s.Write(output); }
                    catch (Exception ex) { _log.Error($"Sink '{s.Name}' failed: {ex.Message}"); }
                }
                FrameReady?.Invoke(output);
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
                _segFps = segs * 1000.0 / elapsed;
                frames = segs = 0;
                statsStart = clock.ElapsedMilliseconds;
                PublishStatus();
            }
        }
    }

    private ISegmenter EnsureSegmenter()
    {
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
            _fg?.Dispose(); _bg?.Dispose();
            _fg = _bg = null;
        }
        IFrameSink[] sinks;
        lock (_sinks) { sinks = _sinks.ToArray(); _sinks.Clear(); }
        foreach (var s in sinks) s.Dispose();
    }
}
