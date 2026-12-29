using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using Microsoft.ML.OnnxRuntime;

namespace LiveBackdrop.Core.Segmentation;

/// <summary>
/// Person matting with Robust Video Matting (Lin et al., 2021; GPL-3.0),
/// MobileNetV3 variant, run locally through ONNX Runtime.
/// </summary>
/// <remarks>
/// RVM is recurrent: it feeds four hidden-state tensors from one frame into
/// the next, which is what gives it stable, flicker-free hair and edges
/// compared with per-frame segmenters. Inputs: <c>src</c> [1,3,H,W] RGB 0..1,
/// <c>r1i..r4i</c>, <c>downsample_ratio</c> [1]. Output used: <c>pha</c> [1,1,H,W].
/// </remarks>
public sealed class RvmSegmenter : ISegmenter, IScalableSegmenter
{
    private InferenceSession _session;
    private readonly int _baseWidth, _baseHeight;
    private int _width, _height;
    private static readonly string[] Inputs = { "src", "r1i", "r2i", "r3i", "r4i", "downsample_ratio" }, Outputs = { "pha", "r1o", "r2o", "r3o", "r4o" };
    private static readonly string[] FixedInputs = Inputs[..5]; // the ratio is built in
    private readonly RunOptions _run = new();
    private float[] _srcData = Array.Empty<float>(); // as big as the largest size so far needs
    private OrtValue _src = null!, _ratio = null!;
    /// <summary>
    /// What the last frame gave: its mask, then the four hidden states that go into the next one as they are.
    /// Copying those into new arrays was about 100 MB a second of garbage, and .NET kept hundreds of MB for it.
    /// </summary>
    private IReadOnlyList<OrtValue> _state = Array.Empty<OrtValue>();
    private AlphaMask _small;
    private double _scale = 1;
    private string _provider;
    private readonly string _modelPath;
    private readonly ILogger _log;

    /// <summary>
    /// Set while the network runs with its sizes built in (see <see cref="FixedSizeModel"/>): on the GPU on Windows, through Core ML on a Mac.
    /// All sizes share these options, and so one GPU device and its memory.
    /// </summary>
    private SessionOptions? _fixed;
    /// <summary>Where Core ML's prepared models are kept, if anywhere.</summary>
    private readonly PreparedModels? _prepared;
    private bool _fixedWorks;
    private double _wanted = 1;
    private long _wantedSince;
    private Task<InferenceSession>? _next;
    private double _nextScale;

    /// <summary>How long a smaller size must be wanted before moving to it, so fidgeting doesn't keep preparing new ones.</summary>
    private const int ShrinkAfterMs = 2000;
    private readonly object _gate = new();

    /// <param name="modelPath">Path to rvm_mobilenetv3_fp32.onnx.</param>
    /// <param name="inputWidth">Width the network runs at; height keeps the frame's aspect ratio.</param>
    /// <param name="aspect">Frame width / height.</param>
    /// <param name="preferNpu">
    /// Try an NPU first (Copilot+ PCs), through any NPU execution provider registered
    /// with ONNX Runtime; falls back to the GPU/CPU if there's none or the model won't run on it.
    /// </param>
    /// <param name="preparedDirectory">A folder of its own for the models Core ML prepares, so later starts are quick. Mac only.</param>
    public RvmSegmenter(string modelPath, int inputWidth, double aspect, bool useGpu, ILogger? log = null, bool preferNpu = false, string? preparedDirectory = null)
    {
        _log = log ??= NullLogger.Instance;
        _modelPath = modelPath;
        if (preparedDirectory is not null && useGpu && OperatingSystem.IsMacOS())
            _prepared = new PreparedModels(preparedDirectory, PreparedVersion(modelPath));
        _baseWidth = Even(Math.Max(64, inputWidth));
        _baseHeight = Even(Math.Max(64, (int)Math.Round(_baseWidth / aspect)));

        _small = Allocate(1);
        InferenceSession? session = null;
        string provider = "";
        if (preferNpu && TryCreateNpuSession(modelPath, log) is { } npu)
        {
            // NPUs support fewer operations: prove the model really runs before trusting it.
            _session = npu.Session;
            try
            {
                var probe = new Frame(_width, _height);
                var m = new AlphaMask(_width, _height);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Segment(probe, m);
                Segment(probe, m); // second run: with the real recurrent-state shapes
                log.Info($"NPU ({npu.Name}) runs the model: {sw.ElapsedMilliseconds / 2} ms per frame on first use");
                session = npu.Session;
                provider = "NPU/" + npu.Name;
            }
            catch (Exception ex)
            {
                log.Warn($"The NPU ({npu.Name}) can't run the model, using the GPU instead: {ex.Message}");
                npu.Session.Dispose();
            }
            Forget();
        }
        if (session is null && useGpu && (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && TryCreateFixedSession() is { } sized)
            (session, provider) = (sized, OperatingSystem.IsMacOS() ? "Core ML" : "GPU/DirectML");
        if (session is null) (session, provider) = CreateSession(modelPath, useGpu, log);
        _session = session;
        _provider = provider;
        log.Info($"Segmenter: {Description}, downsample_ratio={Ratio:0.###}");
    }

    public string Description => $"Robust Video Matting ({_provider}, {_width}x{_height})";

    /// <summary>
    /// Runs the network at a fraction of the configured size, e.g. on a crop
    /// around the person (<see cref="FocusedSegmenter"/>). Resets the recurrent state.
    /// With built-in sizes the new one is prepared in the background, and the network carries on
    /// at its present size until then: same picture, just more or less detail for a moment.
    /// </summary>
    public double InputScale
    {
        get => _wanted;
        set
        {
            value = Math.Clamp(value, 0.25, 1.0);
            lock (_gate)
            {
                if (Same(value, _wanted)) return;
                _wanted = value;
                _wantedSince = Environment.TickCount64;
                if (_fixed is null) _small = Allocate(value);
            }
        }
    }

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;

    /// <summary>Moves to the wanted size once it's ready, and starts preparing it when it isn't.</summary>
    private void FollowWantedSize()
    {
        if (_next is { IsCompleted: true } done)
        {
            _next = null;
            if (!done.IsCompletedSuccessfully)
            {
                StopUsingFixedSizes(done.Exception!.GetBaseException());
                return;
            }
            if (Same(_nextScale, _wanted))
            {
                _session.Dispose();
                _session = done.Result;
                _fixedWorks = false; // until its first frame
                _small = Allocate(_nextScale);
            }
            else done.Result.Dispose(); // changed again meanwhile
        }
        if (_next is not null || Same(_wanted, _scale)) return;
        if (_wanted < _scale && Environment.TickCount64 - _wantedSince < ShrinkAfterMs) return;
        _nextScale = _wanted;
        var (w, h) = SizeAt(_wanted);
        var options = _fixed!;
        _next = Task.Run(() => CreateFixedSession(options, w, h));
    }

    private InferenceSession CreateFixedSession(SessionOptions options, int w, int h)
    {
        try { return Load(); }
        // The model's bytes are done with, but .NET would hold on to those 30 MB or so for minutes.
        finally { GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true); }

        // On its own, so nothing here still refers to the bytes when they're collected.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        InferenceSession Load()
        {
            var model = FixedSizeModel.Create(File.ReadAllBytes(_modelPath), FixedShapes(w, h), "downsample_ratio", RatioAt(w, h));
            if (_prepared is null) return new(model, options);
            return _prepared.Load(SizeName(w, h), dir =>
            {
                if (dir is null) return new InferenceSession(model, options);
                using var keeping = CoreMlOptions(dir);
                return new InferenceSession(model, keeping);
            });
        }
    }

    private static string SizeName(int w, int h) => $"{w}x{h}";

    /// <summary>What Core ML makes depends on macOS, ONNX Runtime and the model.</summary>
    private static string PreparedVersion(string modelPath)
    {
        using var file = File.OpenRead(modelPath);
        var model = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))[..12];
        return $"macos{Environment.OSVersion.Version}-ort{typeof(InferenceSession).Assembly.GetName().Version}-{model}";
    }

    /// <summary>The sizes of the network's inputs and outputs. The hidden states are at a half to a sixteenth of its internal size.</summary>
    internal static Dictionary<string, long[]> FixedShapes(int w, int h)
    {
        float ratio = RatioAt(w, h);
        int iw = (int)MathF.Floor(w * ratio), ih = (int)MathF.Floor(h * ratio);
        var shapes = new Dictionary<string, long[]>
        {
            ["src"] = new long[] { 1, 3, h, w },
            ["fgr"] = new long[] { 1, 3, h, w },
            ["pha"] = new long[] { 1, 1, h, w },
        };
        for (int i = 1; i <= 4; i++)
        {
            int part = 1 << i;
            shapes[$"r{i}i"] = shapes[$"r{i}o"] = new long[] { 1, StateChannels[i - 1], (ih + part - 1) / part, (iw + part - 1) / part };
        }
        return shapes;
    }

    private static readonly int[] StateChannels = { 16, 20, 40, 64 };

    private static SessionOptions GpuOptions()
    {
        var gpu = new SessionOptions
        {
            EnableMemoryPattern = false,   // required by DirectML
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        gpu.AppendExecutionProvider_DML(0);
        return gpu;
    }

    /// <summary>
    /// Core ML runs what it can on the GPU and Neural Engine; the rest stays on the CPU.
    /// Only for the model with its sizes built in: given the flexible one, Core ML's cut-out is wrong.
    /// </summary>
    /// <param name="keepIn">Where to keep what it prepares. Must differ for each size.</param>
    private static SessionOptions CoreMlOptions(string? keepIn = null)
    {
        var coreml = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        var how = new Dictionary<string, string> { ["ModelFormat"] = "MLProgram", ["MLComputeUnits"] = "ALL" };
        if (keepIn is not null) how["ModelCacheDirectory"] = keepIn;
        coreml.AppendExecutionProvider("CoreML", how);
        return coreml;
    }

    private InferenceSession? TryCreateFixedSession()
    {
        try
        {
            _fixed = OperatingSystem.IsMacOS() ? CoreMlOptions() : GpuOptions();
            var session = CreateFixedSession(_fixed, _width, _height);
            Forget(); // the starting states now need their full size
            return session;
        }
        catch (Exception ex)
        {
            _log.Info("Built-in picture sizes aren't available: " + ex.Message);
            _fixed?.Dispose();
            _fixed = null;
            Forget();
            return null;
        }
    }

    /// <summary>Goes back to the model as it was made, which takes any size but is slower.</summary>
    private void StopUsingFixedSizes(Exception why)
    {
        _log.Warn("Built-in picture sizes don't work here, going back to flexible ones: " + why.Message);
        _session.Dispose();
        FinishNext();
        _prepared?.Forget(SizeName(_width, _height));
        _fixed!.Dispose();
        _fixed = null;
        (_session, _provider) = CreateSession(_modelPath, true, _log);
        _small = Allocate(_wanted);
    }

    /// <summary>A size still being prepared uses the shared options, so they can't go before it does.</summary>
    private void FinishNext()
    {
        if (_next is null) return;
        try { _next.Result.Dispose(); } catch (AggregateException) { }
        _next = null;
    }

    /// <summary>RVM's guidance: pick a ratio so the internal resolution is ~256-512 px.</summary>
    private static float RatioAt(int w, int h) => (float)Math.Clamp(512.0 / Math.Max(w, h), 0.1, 1.0);
    private float Ratio => RatioAt(_width, _height);

    /// <summary>Smaller sizes stay multiples of 16, which the network's down/upsampling needs.</summary>
    private (int Width, int Height) SizeAt(double scale) => scale >= 1
        ? (_baseWidth, _baseHeight)
        : (Math.Max(64, (int)Math.Round(_baseWidth * scale / 16) * 16), Math.Max(64, (int)Math.Round(_baseHeight * scale / 16) * 16));

    private AlphaMask Allocate(double scale)
    {
        _scale = scale;
        (_width, _height) = SizeAt(scale);
        _src?.Dispose();
        _ratio?.Dispose();
        int n = 3 * _height * _width;
        if (_srcData.Length < n) _srcData = new float[n];
        _src = OrtValue.CreateTensorValueFromMemory(OrtMemoryInfo.DefaultInstance, _srcData.AsMemory(0, n), new long[] { 1, 3, _height, _width });
        _ratio = OrtValue.CreateTensorValueFromMemory(new[] { Ratio }, new long[] { 1 });
        Forget();
        return new AlphaMask(_width, _height);
    }

    private static (InferenceSession Session, string Name)? TryCreateNpuSession(string modelPath, ILogger log)
    {
        try
        {
            var env = OrtEnv.Instance();
            var npus = env.GetEpDevices().Where(d => d.HardwareDevice.Type == OrtHardwareDeviceType.NPU).ToList();
            if (npus.Count == 0)
            {
                log.Info("No NPU is available to the AI runtime on this PC.");
                return null;
            }
            string ep = npus[0].EpName;
            var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
            options.AppendExecutionProvider(env, npus.Where(d => d.EpName == ep).ToList(), new Dictionary<string, string>());
            return (new InferenceSession(modelPath, options), $"{ep}, {npus[0].HardwareDevice.Vendor}");
        }
        catch (Exception ex)
        {
            log.Warn("Couldn't use the NPU: " + ex.Message);
            return null;
        }
    }

    private static (InferenceSession, string) CreateSession(string modelPath, bool useGpu, ILogger log)
    {
        if (useGpu && OperatingSystem.IsWindows())
        {
            try
            {
                using var gpu = GpuOptions();
                return (new InferenceSession(modelPath, gpu), "GPU/DirectML");
            }
            catch (Exception ex)
            {
                log.Warn($"GPU inference unavailable, using CPU: {ex.Message}");
            }
        }

        // On a Mac, Core ML gets the flexible model wrong (see CoreMlOptions), so without built-in sizes it's the CPU.
        var cpu = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
        };
        return (new InferenceSession(modelPath, cpu), "CPU");
    }

    /// <summary>
    /// Starts over: zeros in place of the states tell the network there was no frame before.
    /// One each is enough, except with built-in sizes, where they must have their real size.
    /// </summary>
    private void Forget()
    {
        var size = _fixed is null ? (1, 1) : (_width, _height);
        if (_blank.Count == 0 || _blankFor != size)
        {
            Keep(Array.Empty<OrtValue>());
            foreach (var v in _blank) v.Dispose();
            var shapes = _fixed is null ? null : FixedShapes(_width, _height);
            _blank = Enumerable.Range(0, 5).Select(i =>
            {
                var dims = i > 0 && shapes is not null ? shapes[$"r{i}i"] : new long[] { 1, 1, 1, 1 };
                return OrtValue.CreateTensorValueFromMemory(new float[dims.Aggregate(1L, (a, b) => a * b)], dims);
            }).ToArray();
            _blankFor = size;
        }
        Keep(_blank);
    }

    /// <summary>The zeros <see cref="Forget"/> starts from. Kept, because it's called at every zoom and they take 3 MB.</summary>
    private IReadOnlyList<OrtValue> _blank = Array.Empty<OrtValue>();
    private (int, int) _blankFor;

    private void Keep(IReadOnlyList<OrtValue> state)
    {
        var old = _state;
        _state = state;
        if (!ReferenceEquals(old, _blank)) foreach (var v in old) v.Dispose();
    }

    public void Reset()
    {
        lock (_gate) Forget();
    }

    public void Segment(Frame frame, AlphaMask mask)
    {
        lock (_gate)
        {
            if (_fixed is not null) FollowWantedSize();
            FillInput(frame);

            try
            {
                Keep(Run());
                _fixedWorks = _fixed is not null;
            }
            catch (OnnxRuntimeException ex) when (_fixed is not null && !_fixedWorks)
            {
                StopUsingFixedSizes(ex);
                FillInput(frame);
                Keep(Run());
            }
            var results = _state;

            var pha = results[0].GetTensorDataAsSpan<float>();
            var dst = _small.Data;
            for (int i = 0; i < dst.Length; i++) dst[i] = ToByte(pha[i]);
            // Scale up along the picture's own edges (plain bilinear if it's the same size or switched off).
            if (SharpEdges && mask.Width == frame.Width && mask.Height == frame.Height && mask.Width > _small.Width)
                _upsampler.Upsample(_srcData, _small, frame, mask);
            else AlphaMask.Resize(_small, mask);
        }
    }

    private IReadOnlyList<OrtValue> Run() => _fixed is null
        ? _session.Run(_run, Inputs, new[] { _src, _state[1], _state[2], _state[3], _state[4], _ratio }, Outputs)
        : _session.Run(_run, FixedInputs, new[] { _src, _state[1], _state[2], _state[3], _state[4] }, Outputs);

    private readonly GuidedUpsampler _upsampler = new();

    /// <summary>Scale the AI's cut-out up with a guided filter rather than bilinear (crisper hair and outlines).</summary>
    public bool SharpEdges { get; set; } = true;

    // Bilinear-ish resample of the BGRA frame into planar RGB floats.
    private void FillInput(Frame frame)
    {
        var s = frame.Data;
        var buf = _srcData;
        int fw = frame.Width, fh = frame.Height, w = _width, h = _height, plane = w * h;
        float kx = fw / (float)w, ky = fh / (float)h;
        const float inv = 1f / 255f;

        for (int y = 0; y < h; y++)
        {
            int sy = Math.Min(fh - 1, (int)((y + 0.5f) * ky));
            int srow = sy * fw * 4;
            for (int x = 0; x < w; x++)
            {
                int sx = Math.Min(fw - 1, (int)((x + 0.5f) * kx));
                int si = srow + sx * 4;
                int o = y * w + x;
                buf[o] = s[si + 2] * inv;             // R
                buf[plane + o] = s[si + 1] * inv;     // G
                buf[2 * plane + o] = s[si] * inv;     // B
            }
        }
    }

    private static byte ToByte(float v) => v <= 0 ? (byte)0 : v >= 1 ? (byte)255 : (byte)(v * 255f + 0.5f);
    private static int Even(int v) => v & ~1;

    public void Dispose()
    {
        lock (_gate)
        {
            _session.Dispose();
            FinishNext();
            _fixed?.Dispose();
            _fixed = null;
            Keep(Array.Empty<OrtValue>());
            foreach (var v in _blank) v.Dispose();
            _src.Dispose();
            _ratio.Dispose();
            _run.Dispose();
        }
    }
}
