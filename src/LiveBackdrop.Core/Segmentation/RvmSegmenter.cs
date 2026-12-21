using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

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
    private DenseTensor<float> _src;
    private DenseTensor<float> _ratio;
    private DenseTensor<float>[] _state;
    private AlphaMask _small;
    private double _scale = 1;
    private readonly string _provider;
    private readonly object _gate = new();

    /// <param name="modelPath">Path to rvm_mobilenetv3_fp32.onnx.</param>
    /// <param name="inputWidth">Width the network runs at; height keeps the frame's aspect ratio.</param>
    /// <param name="aspect">Frame width / height.</param>
    /// <param name="preferNpu">
    /// Try an NPU first (Copilot+ PCs), through any NPU execution provider registered
    /// with ONNX Runtime; falls back to the GPU/CPU if there's none or the model won't run on it.
    /// </param>
    public RvmSegmenter(string modelPath, int inputWidth, double aspect, bool useGpu, ILogger? log = null, bool preferNpu = false)
    {
        log ??= NullLogger.Instance;
        _baseWidth = Even(Math.Max(64, inputWidth));
        _baseHeight = Even(Math.Max(64, (int)Math.Round(_baseWidth / aspect)));

        Allocate(1, out _src, out _ratio, out _small);
        _state = InitialState();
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
            _state = InitialState();
        }
        if (session is null) (session, provider) = CreateSession(modelPath, useGpu, log);
        _session = session;
        _provider = provider;
        log.Info($"Segmenter: {Description}, downsample_ratio={_ratio.Buffer.Span[0]:0.###}");
    }

    public string Description => $"Robust Video Matting ({_provider}, {_width}x{_height})";

    /// <summary>
    /// Runs the network at a fraction of the configured size, e.g. on a crop
    /// around the person (<see cref="FocusedSegmenter"/>). Resets the recurrent state.
    /// </summary>
    public double InputScale
    {
        get => _scale;
        set
        {
            value = Math.Clamp(value, 0.25, 1.0);
            lock (_gate)
            {
                if (Math.Abs(value - _scale) < 1e-6) return;
                Allocate(value, out _src, out _ratio, out _small);
                _state = InitialState();
            }
        }
    }

    private void Allocate(double scale, out DenseTensor<float> src, out DenseTensor<float> ratioTensor, out AlphaMask small)
    {
        _scale = scale;
        // Smaller sizes stay multiples of 16, which the network's down/upsampling needs.
        _width = scale >= 1 ? _baseWidth : Math.Max(64, (int)Math.Round(_baseWidth * scale / 16) * 16);
        _height = scale >= 1 ? _baseHeight : Math.Max(64, (int)Math.Round(_baseHeight * scale / 16) * 16);
        src = new DenseTensor<float>(new[] { 1, 3, _height, _width });
        // RVM's guidance: pick a ratio so the internal resolution is ~256-512 px.
        float ratio = (float)Math.Clamp(512.0 / Math.Max(_width, _height), 0.1, 1.0);
        ratioTensor = new DenseTensor<float>(new[] { ratio }, new[] { 1 });
        small = new AlphaMask(_width, _height);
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
                var gpu = new SessionOptions
                {
                    EnableMemoryPattern = false,   // required by DirectML
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                };
                gpu.AppendExecutionProvider_DML(0);
                return (new InferenceSession(modelPath, gpu), "GPU/DirectML");
            }
            catch (Exception ex)
            {
                log.Warn($"GPU inference unavailable, using CPU: {ex.Message}");
            }
        }

        if (useGpu && OperatingSystem.IsMacOS())
        {
            try
            {
                // Core ML runs what it can on the GPU and Neural Engine; the rest stays on the CPU.
                var coreml = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                coreml.AppendExecutionProvider_CoreML(CoreMLFlags.COREML_FLAG_ENABLE_ON_SUBGRAPH);
                return (new InferenceSession(modelPath, coreml), "Core ML");
            }
            catch (Exception ex)
            {
                log.Warn($"Core ML unavailable, using CPU: {ex.Message}");
            }
        }

        var cpu = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
        };
        return (new InferenceSession(modelPath, cpu), "CPU");
    }

    private static DenseTensor<float>[] InitialState() =>
        Enumerable.Range(0, 4).Select(_ => new DenseTensor<float>(new[] { 1, 1, 1, 1 })).ToArray();

    public void Reset()
    {
        lock (_gate) _state = InitialState();
    }

    public void Segment(Frame frame, AlphaMask mask)
    {
        lock (_gate)
        {
            FillInput(frame);

            var inputs = new List<NamedOnnxValue>(6)
            {
                NamedOnnxValue.CreateFromTensor("src", _src),
                NamedOnnxValue.CreateFromTensor("r1i", _state[0]),
                NamedOnnxValue.CreateFromTensor("r2i", _state[1]),
                NamedOnnxValue.CreateFromTensor("r3i", _state[2]),
                NamedOnnxValue.CreateFromTensor("r4i", _state[3]),
                NamedOnnxValue.CreateFromTensor("downsample_ratio", _ratio),
            };

            using var results = _session.Run(inputs, new[] { "pha", "r1o", "r2o", "r3o", "r4o" });
            var map = results.ToDictionary(r => r.Name);

            var pha = map["pha"].AsTensor<float>();
            var dst = _small.Data;
            if (pha is DenseTensor<float> dense)
            {
                var span = dense.Buffer.Span;
                for (int i = 0; i < dst.Length; i++) dst[i] = ToByte(span[i]);
            }
            else
            {
                int i = 0;
                foreach (var v in pha) dst[i++] = ToByte(v);
            }

            _state = new[]
            {
                map["r1o"].AsTensor<float>().ToDenseTensor(),
                map["r2o"].AsTensor<float>().ToDenseTensor(),
                map["r3o"].AsTensor<float>().ToDenseTensor(),
                map["r4o"].AsTensor<float>().ToDenseTensor(),
            };
            // Scale up along the picture's own edges (plain bilinear if it's the same size or switched off).
            if (SharpEdges && mask.Width == frame.Width && mask.Height == frame.Height && mask.Width > _small.Width)
                _upsampler.Upsample(_src.Buffer, _small, frame, mask);
            else AlphaMask.Resize(_small, mask);
        }
    }

    private readonly GuidedUpsampler _upsampler = new();

    /// <summary>Scale the AI's cut-out up with a guided filter rather than bilinear (crisper hair and outlines).</summary>
    public bool SharpEdges { get; set; } = true;

    // Bilinear-ish resample of the BGRA frame into planar RGB floats.
    private void FillInput(Frame frame)
    {
        var s = frame.Data;
        var buf = _src.Buffer.Span;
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

    public void Dispose() => _session.Dispose();
}
