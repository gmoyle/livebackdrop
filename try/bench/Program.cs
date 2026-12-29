using System.Diagnostics;
using LiveBackdrop.Core.Segmentation;
using Microsoft.ML.OnnxRuntime;

var bytes = File.ReadAllBytes(args[0]);
var raw = File.ReadAllBytes(args[1]); // 512x288, planar G, B, R floats
string mode = args[2];
bool fix = mode.EndsWith("fixed");
const int SW = 512, SH = 288;
var g = new float[raw.Length / 4];
Buffer.BlockCopy(raw, 0, g, 0, raw.Length);

OrtValue Z(params long[] d) => OrtValue.CreateTensorValueFromMemory(new float[d.Aggregate(1L, (a, b) => a * b)], d);

SessionOptions Opt(bool cpu, int w = 0, int h = 0)
{
    var o = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
    if (cpu || mode.StartsWith("cpu")) o.IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2);
    else if (mode.StartsWith("mlprogram")) o.AppendExecutionProvider("CoreML", new Dictionary<string, string> { ["ModelFormat"] = "MLProgram", ["MLComputeUnits"] = "ALL", ["ModelCacheDirectory"] = mode.Contains("cache") ? Directory.CreateDirectory(Path.GetFullPath($"cache/{w}x{h}")).FullName : "" });
    else o.AppendExecutionProvider_CoreML(CoreMLFlags.COREML_FLAG_ENABLE_ON_SUBGRAPH);
    return o;
}

float[] Go(bool plain, int W, int H, out string line)
{
    int k = SW / W;
    var d = new float[3 * W * H];
    int[] from = { 2, 0, 1 };
    for (int c = 0; c < 3; c++) for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) d[c * W * H + y * W + x] = g[from[c] * SW * SH + y * k * SW + x * k];
    bool f = fix && !plain;
    int[] ch = { 16, 20, 40, 64 };
    var shapes = new Dictionary<string, long[]> { ["src"] = new long[] { 1, 3, H, W }, ["fgr"] = new long[] { 1, 3, H, W }, ["pha"] = new long[] { 1, 1, H, W } };
    for (int i = 1; i <= 4; i++) shapes[$"r{i}i"] = shapes[$"r{i}o"] = new long[] { 1, ch[i - 1], H >> i, W >> i };
    var sw = Stopwatch.StartNew();
    using var s = new InferenceSession(f ? FixedSizeModel.Create(bytes, shapes, "downsample_ratio", 1f) : bytes, Opt(plain, W, H));
    long make = sw.ElapsedMilliseconds;
    using var ro = new RunOptions();
    using var src = OrtValue.CreateTensorValueFromMemory(d, new long[] { 1, 3, H, W });
    using var ratio = OrtValue.CreateTensorValueFromMemory(new[] { 1f }, new long[] { 1 });
    IReadOnlyList<OrtValue> st = new[] { Z(1) }.Concat(Enumerable.Range(1, 4).Select(i => f ? Z(shapes[$"r{i}i"]) : Z(1, 1, 1, 1))).ToArray();
    var names = new[] { "src", "r1i", "r2i", "r3i", "r4i", "downsample_ratio" };
    double cpu = 0;
    float[] keep = Array.Empty<float>();
    var t = new Stopwatch();
    int n = plain ? 20 : 40;
    double firstMs = 0;
    for (int i = 0; i < n; i++)
    {
        if (i == 10) { cpu = Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds; t.Start(); }
        var r = s.Run(ro, f ? names[..5] : names, f ? new[] { src, st[1], st[2], st[3], st[4] } : new[] { src, st[1], st[2], st[3], st[4], ratio }, new[] { "pha", "r1o", "r2o", "r3o", "r4o" });
        foreach (var x in st) x.Dispose();
        st = r;
        if (i == 0) firstMs = sw.Elapsed.TotalMilliseconds - make;
        if (i == 19) keep = r[0].GetTensorDataAsSpan<float>().ToArray();
    }
    t.Stop();
    var p = Process.GetCurrentProcess();
    line = $"{mode} {W}x{H}: prepare {make} ms, first frame {firstMs:0} ms, frame {t.ElapsedMilliseconds / (double)(n - 10):0.0} ms, cpu {(p.TotalProcessorTime.TotalMilliseconds - cpu) / (n - 10):0.0} ms, memory {p.WorkingSet64 >> 20} MB";
    foreach (var x in st) x.Dispose();
    return keep;
}

foreach (var (W, H) in new[] { (512, 288), (256, 144) })
{
    var a = Go(false, W, H, out var line);
    var b = Go(true, W, H, out _);
    Console.WriteLine($"{line}, person {a.Count(v => v > .8f) * 100 / a.Length}%, largest difference from CPU {a.Zip(b, (x, y) => Math.Abs(x - y)).Max() * 255:0.0} of 255");
}
