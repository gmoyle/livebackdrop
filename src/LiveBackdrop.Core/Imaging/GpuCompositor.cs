using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LiveBackdrop.Core.Diagnostics;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LiveBackdrop.Core.Imaging;

/// <summary>The render thread's image work done somewhere faster than the CPU.</summary>
public interface IGpuEffects : IDisposable
{
    string Name { get; }
    /// <summary>As <see cref="Compositor.PrepareBackground"/>; the result also stays on the device for <see cref="Blend"/>.</summary>
    void PrepareBackground(Frame background, int blurPercent, ColorAdjustment color);
    /// <summary>
    /// As <see cref="Compositor.Blend"/>, over the last prepared background.
    /// With a null <paramref name="output"/> the result stays on the device
    /// (for <see cref="ToNv12"/> or <see cref="ReadResult"/>).
    /// </summary>
    void Blend(Frame foreground, AlphaMask mask, Frame? output, ChannelGains gains = default);
    /// <summary>Whether <see cref="ToNv12"/> works at this size.</summary>
    bool SupportsNv12 { get; }
    /// <summary>The last blend as NV12, exactly as <see cref="Nv12Converter"/> would make it.</summary>
    void ToNv12(byte[] nv12);
    /// <summary>The last blend as BGRA.</summary>
    void ReadResult(Frame output);
}

/// <summary>
/// Does the render thread's per-frame image work on the GPU with Direct3D 11
/// compute shaders: the background's quarter-resolution blur, colour
/// correction, and blending you over it. The arithmetic matches
/// <see cref="Compositor"/> and <see cref="ColorCorrector"/> (integer box
/// sums, the same rounding), so switching between the two is invisible.
/// The prepared background stays on the GPU between frames; only new camera
/// frames go up and the finished frame comes back.
/// </summary>
/// <remarks>
/// Shaders are compiled when it starts, by the shader compiler that ships
/// with Windows (d3dcompiler_47). Pixels travel as packed BGRA uints in
/// structured buffers, which keeps the shaders simple and the copies exact.
/// Must be used from one thread (the D3D11 immediate context isn't thread-safe).
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class GpuCompositor : IGpuEffects
{
    private const int Factor = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Params
    {
        public uint W, H, SW, SH;
        public uint Radius, Blurred, DoSat, DoGain;
        public float Sat, GainB, GainG, GainR;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID3D11ComputeShader _down, _blurH, _blurV, _finish, _blend, _nv12;
    private readonly ID3D11Buffer _params;
    private readonly int _w, _h, _sw, _sh;
    private readonly GpuBuffer _bgIn, _smallA, _smallB, _prepared, _fg, _mask, _out, _lut;
    private readonly GpuBuffer? _nv12Out;
    private readonly ID3D11Buffer _staging;
    private readonly uint[] _lutData = new uint[256];
    private ColorAdjustment? _lutFor;
    private bool _haveBackground;

    public string Adapter { get; }
    public string Name => Adapter;

    private GpuCompositor(ID3D11Device device, ID3D11DeviceContext ctx, string adapter, int width, int height)
    {
        _device = device;
        _ctx = ctx;
        Adapter = adapter;
        _w = width;
        _h = height;
        _sw = Math.Max(1, width / Factor);
        _sh = Math.Max(1, height / Factor);

        _down = Compile("Down");
        _blurH = Compile("BlurH");
        _blurV = Compile("BlurV");
        _finish = Compile("Finish");
        _blend = Compile("Blend");
        _nv12 = Compile("Nv12");
        _params = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Params>(), BindFlags.ConstantBuffer, ResourceUsage.Default));

        int n = width * height;
        _bgIn = new GpuBuffer(device, n);
        _smallA = new GpuBuffer(device, _sw * _sh);
        _smallB = new GpuBuffer(device, _sw * _sh);
        _prepared = new GpuBuffer(device, n);
        _fg = new GpuBuffer(device, n);
        _mask = new GpuBuffer(device, n / 4);
        _out = new GpuBuffer(device, n);
        _lut = new GpuBuffer(device, 256);
        if (SupportsNv12) _nv12Out = new GpuBuffer(device, n * 3 / 8);
        _staging = device.CreateBuffer(new BufferDescription((uint)(n * 4), BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, ResourceOptionFlags.BufferStructured, 4));
    }

    /// <summary>
    /// A compositor on the best GPU, or on Windows' software rasterizer (WARP)
    /// if <paramref name="allowSoftware"/>; null if neither works here.
    /// </summary>
    public static GpuCompositor? TryCreate(int width, int height, ILogger? log = null, bool allowSoftware = false)
    {
        log ??= NullLogger.Instance;
        if (!OperatingSystem.IsWindows()) return null;
        if (width * height % 4 != 0) return null;
        foreach (var type in allowSoftware ? new[] { DriverType.Hardware, DriverType.Warp } : new[] { DriverType.Hardware })
        {
            try
            {
                var hr = D3D11.D3D11CreateDevice(null, type, DeviceCreationFlags.None, new[] { FeatureLevel.Level_11_0 }, out ID3D11Device? device, out ID3D11DeviceContext? ctx);
                if (hr.Failure || device is null || ctx is null) continue;
                string name = type == DriverType.Warp ? "WARP (software)" : AdapterName(device);
                if (type == DriverType.Hardware && name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) && !allowSoftware)
                {
                    // No real GPU driver: the CPU path is faster than emulating one.
                    ctx.Dispose(); device.Dispose();
                    continue;
                }
                var c = new GpuCompositor(device, ctx, name, width, height);
                log.Info($"Effects on the GPU: {name}");
                return c;
            }
            catch (Exception ex)
            {
                log.Warn($"GPU effects unavailable ({type}): {ex.Message}");
            }
        }
        return null;
    }

    private static string AdapterName(ID3D11Device device)
    {
        try
        {
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            return adapter.Description.Description;
        }
        catch { return "GPU"; }
    }

    private ID3D11ComputeShader Compile(string entry)
    {
        ReadOnlyMemory<byte> code = Compiler.Compile(Shaders, entry, "LiveBackdrop.hlsl", "cs_5_0");
        return _device.CreateComputeShader(code.Span);
    }

    /// <summary>
    /// Blurs and colour-corrects <paramref name="background"/> in place, like
    /// <see cref="Compositor.PrepareBackground"/>, and keeps the result on the
    /// GPU for <see cref="Blend"/>.
    /// </summary>
    public void PrepareBackground(Frame background, int blurPercent, ColorAdjustment color)
    {
        Check(background);
        int radius = Compositor.BlurRadiusFor(blurPercent, background.Height);
        int smallRadius = Math.Max(1, radius / Factor);
        UpdateLut(color);
        _bgIn.Upload(_ctx, background.Data);

        var p = new Params
        {
            W = (uint)_w, H = (uint)_h, SW = (uint)_sw, SH = (uint)_sh,
            Radius = (uint)smallRadius, Blurred = radius > 0 ? 1u : 0u,
            DoSat = color.Saturation != 0 ? 1u : 0u,
            Sat = 1f + Math.Clamp(color.Saturation, -100, 100) / 100f,
        };
        _ctx.UpdateSubresource(in p, _params);
        _ctx.CSSetConstantBuffers(0, new[] { _params });

        if (radius > 0)
        {
            Run(_down, _sw, _sh, _smallA, _bgIn);
            for (int i = 0; i < 3; i++)
            {
                Run(_blurH, _sw, _sh, _smallB, _smallA);
                Run(_blurV, _sw, _sh, _smallA, _smallB);
            }
            Run(_finish, _w, _h, _prepared, _smallA, _lut);
        }
        else Run(_finish, _w, _h, _prepared, _bgIn, _lut);

        _haveBackground = true;
        Download(_prepared, background.Data);
    }

    /// <summary>Like <see cref="Compositor.Blend"/>, over the last prepared background.</summary>
    public void Blend(Frame foreground, AlphaMask mask, Frame? output, ChannelGains gains = default)
    {
        if (gains == default) gains = ChannelGains.One;
        Check(foreground);
        if (output is not null) Check(output);
        if (mask.Width != _w || mask.Height != _h) throw new ArgumentException("Mask must match the frame size.", nameof(mask));
        if (!_haveBackground) throw new InvalidOperationException("Prepare a background first.");
        _fg.Upload(_ctx, foreground.Data);
        _mask.Upload(_ctx, mask.Data);
        var p = new Params
        {
            W = (uint)_w, H = (uint)_h, SW = (uint)_sw, SH = (uint)_sh,
            DoGain = gains.IsOne ? 0u : 1u, GainB = gains.B, GainG = gains.G, GainR = gains.R,
        };
        _ctx.UpdateSubresource(in p, _params);
        _ctx.CSSetConstantBuffers(0, new[] { _params });
        Run(_blend, _w, _h, _out, _fg, _prepared, _mask);
        _haveResult = true;
        if (output is null) return;
        Download(_out, output.Data);
        output.TimestampMs = foreground.TimestampMs;
    }

    private bool _haveResult;

    /// <summary>NV12 is made four pixels across at a time, so the width must be a multiple of 4.</summary>
    public bool SupportsNv12 => _w % 4 == 0 && _h % 2 == 0;

    public void ToNv12(byte[] nv12)
    {
        if (_nv12Out is null) throw new NotSupportedException($"NV12 needs a width that's a multiple of 4 (this is {_w}).");
        if (!_haveResult) throw new InvalidOperationException("Blend first.");
        int bytes = Nv12Converter.BufferSize(_w, _h);
        if (nv12.Length < bytes) throw new ArgumentException("NV12 buffer too small.", nameof(nv12));
        var p = new Params { W = (uint)_w, H = (uint)_h, SW = (uint)_sw, SH = (uint)_sh };
        _ctx.UpdateSubresource(in p, _params);
        _ctx.CSSetConstantBuffers(0, new[] { _params });
        Run(_nv12, _w / 4, _h / 2, _nv12Out, _out);
        Download(_nv12Out, nv12, bytes);
    }

    public void ReadResult(Frame output)
    {
        Check(output);
        if (!_haveResult) throw new InvalidOperationException("Blend first.");
        Download(_out, output.Data);
    }

    private void Check(Frame f)
    {
        if (f.Width != _w || f.Height != _h) throw new ArgumentException($"Frame must be {_w}x{_h}.");
    }

    private void UpdateLut(ColorAdjustment color)
    {
        if (Equals(_lutFor, color)) return;
        var (b, g, r) = ColorCorrector.Tables(color);
        for (int v = 0; v < 256; v++) _lutData[v] = b[v] | (uint)g[v] << 8 | (uint)r[v] << 16;
        _lut.Upload(_ctx, MemoryMarshal.AsBytes(_lutData.AsSpan()));
        _lutFor = color;
    }

    private void Run(ID3D11ComputeShader shader, int w, int h, GpuBuffer output, params GpuBuffer[] inputs)
    {
        _ctx.CSSetShader(shader);
        var srvs = new ID3D11ShaderResourceView[3];
        for (int i = 0; i < inputs.Length; i++) srvs[i] = inputs[i].Srv;
        _ctx.CSSetShaderResources(0, srvs);
        _ctx.CSSetUnorderedAccessViews(0, new[] { output.Uav });
        _ctx.Dispatch((uint)(w + 7) / 8, (uint)(h + 7) / 8, 1);
        // Unbind so the output can be an input of the next pass.
        _ctx.CSSetShaderResources(0, new ID3D11ShaderResourceView[3]);
        _ctx.CSSetUnorderedAccessViews(0, new ID3D11UnorderedAccessView[1]);
    }

    private void Download(GpuBuffer src, byte[] dst, int? bytes = null)
    {
        int n = bytes ?? _w * _h * 4;
        // The staging buffer is frame-sized; copy just the part in use.
        _ctx.CopySubresourceRegion(_staging, 0, 0, 0, 0, src.Buffer, 0, new Vortice.Mathematics.Box(0, 0, 0, n, 1, 1));
        var map = _ctx.Map(_staging, 0, MapMode.Read);
        try { Marshal.Copy(map.DataPointer, dst, 0, Math.Min(dst.Length, n)); }
        finally { _ctx.Unmap(_staging, 0); }
    }

    public void Dispose()
    {
        foreach (var b in new[] { _bgIn, _smallA, _smallB, _prepared, _fg, _mask, _out, _lut }) b.Dispose();
        _nv12Out?.Dispose();
        _staging.Dispose();
        _params.Dispose();
        foreach (var s in new[] { _down, _blurH, _blurV, _finish, _blend, _nv12 }) s.Dispose();
        _ctx.ClearState();
        _ctx.Dispose();
        _device.Dispose();
    }

    private sealed class GpuBuffer : IDisposable
    {
        public ID3D11Buffer Buffer { get; }
        public ID3D11ShaderResourceView Srv { get; }
        public ID3D11UnorderedAccessView Uav { get; }
        private readonly int _bytes;

        public GpuBuffer(ID3D11Device device, int elements)
        {
            _bytes = elements * 4;
            Buffer = device.CreateBuffer(new BufferDescription((uint)_bytes, BindFlags.ShaderResource | BindFlags.UnorderedAccess,
                ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
            Srv = device.CreateShaderResourceView(Buffer, new ShaderResourceViewDescription(Buffer, Format.Unknown, 0, (uint)elements));
            Uav = device.CreateUnorderedAccessView(Buffer, new UnorderedAccessViewDescription(Buffer, Format.Unknown, 0, (uint)elements));
        }

        public void Upload(ID3D11DeviceContext ctx, ReadOnlySpan<byte> data)
        {
            if (data.Length < _bytes) throw new ArgumentException("Not enough data for the buffer.");
            ctx.UpdateSubresource(data[.._bytes], Buffer);
        }

        public void Dispose()
        {
            Uav.Dispose();
            Srv.Dispose();
            Buffer.Dispose();
        }
    }

    // Mirrors Compositor (Downsample, BoxBlur, Upsample, Blend) and ColorCorrector.
    private const string Shaders = """
        cbuffer P : register(b0)
        {
            uint W; uint H; uint SW; uint SH;
            uint Radius; uint Blurred; uint DoSat; uint DoGain;
            float Sat; float GainB; float GainG; float GainR;
        };
        StructuredBuffer<uint> In0 : register(t0);
        StructuredBuffer<uint> In1 : register(t1);
        StructuredBuffer<uint> In2 : register(t2);
        RWStructuredBuffer<uint> Out0 : register(u0);

        uint3 Unpack(uint p) { return uint3(p & 255, (p >> 8) & 255, (p >> 16) & 255); }
        uint Pack(uint3 c) { return c.x | (c.y << 8) | (c.z << 16) | 0xFF000000u; }

        [numthreads(8, 8, 1)]
        void Down(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= SW || id.y >= SH) return;
            uint fx = W / SW, fy = H / SH;
            uint3 sum = 0;
            for (uint j = 0; j < fy; j++)
                for (uint i = 0; i < fx; i++)
                    sum += Unpack(In0[(id.y * fy + j) * W + id.x * fx + i]);
            Out0[id.y * SW + id.x] = Pack(sum / (fx * fy));
        }

        [numthreads(8, 8, 1)]
        void BlurH(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= SW || id.y >= SH) return;
            int r = (int)Radius;
            uint3 sum = 0;
            for (int k = -r; k <= r; k++)
                sum += Unpack(In0[id.y * SW + (uint)clamp((int)id.x + k, 0, (int)SW - 1)]);
            Out0[id.y * SW + id.x] = Pack((sum + Radius) / (2 * Radius + 1));
        }

        [numthreads(8, 8, 1)]
        void BlurV(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= SW || id.y >= SH) return;
            int r = (int)Radius;
            uint3 sum = 0;
            for (int k = -r; k <= r; k++)
                sum += Unpack(In0[(uint)clamp((int)id.y + k, 0, (int)SH - 1) * SW + id.x]);
            Out0[id.y * SW + id.x] = Pack((sum + Radius) / (2 * Radius + 1));
        }

        int ClampByte(float v) { return v <= 0 ? 0 : v >= 255 ? 255 : (int)(v + 0.5f); }

        [numthreads(8, 8, 1)]
        void Finish(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= W || id.y >= H) return;
            uint3 c;
            if (Blurred != 0)
            {
                // Bilinear upsample, as Compositor.Upsample.
                float kx = SW / (float)W, ky = SH / (float)H;
                float fy = clamp((id.y + 0.5f) * ky - 0.5f, 0, SH - 1);
                float fx = clamp((id.x + 0.5f) * kx - 0.5f, 0, SW - 1);
                uint y0 = (uint)fy, y1 = min(y0 + 1, SH - 1);
                uint x0 = (uint)fx, x1 = min(x0 + 1, SW - 1);
                float wy = fy - y0, wx = fx - x0;
                float3 a = Unpack(In0[y0 * SW + x0]), b = Unpack(In0[y0 * SW + x1]);
                float3 d = Unpack(In0[y1 * SW + x0]), e = Unpack(In0[y1 * SW + x1]);
                float3 top = a + (b - a) * wx, bot = d + (e - d) * wx;
                c = (uint3)(top + (bot - top) * wy + 0.5f);
            }
            else c = Unpack(In0[id.y * W + id.x]);

            // Colour: per-channel tables (brightness, contrast, warmth), then saturation.
            int b2 = (int)(In1[c.x] & 255), g2 = (int)((In1[c.y] >> 8) & 255), r2 = (int)((In1[c.z] >> 16) & 255);
            if (DoSat != 0)
            {
                float l = 0.114f * b2 + 0.587f * g2 + 0.299f * r2;
                b2 = ClampByte(l + (b2 - l) * Sat);
                g2 = ClampByte(l + (g2 - l) * Sat);
                r2 = ClampByte(l + (r2 - l) * Sat);
            }
            Out0[id.y * W + id.x] = Pack(uint3(b2, g2, r2));
        }

        [numthreads(8, 8, 1)]
        void Blend(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= W || id.y >= H) return;
            uint i = id.y * W + id.x;
            uint a = (In2[i >> 2] >> ((i & 3) * 8)) & 255;
            uint3 f = Unpack(In0[i]), b = Unpack(In1[i]);
            if (DoGain != 0) f = min(255u, (uint3)(float3(f) * float3(GainB, GainG, GainR) + 0.5f));
            Out0[i] = Pack((f * a + b * (255 - a) + 127) / 255);
        }

        // Mirrors Nv12Converter. One thread per 4x2 block of pixels: two uints of Y
        // (one per row) and one uint of interleaved UV (two 2x2 blocks).
        int LumaOf(uint3 c) { return ((66 * (int)c.z + 129 * (int)c.y + 25 * (int)c.x + 128) >> 8) + 16; }
        uint ClampU(int v) { return (uint)clamp(v, 0, 255); }

        [numthreads(8, 8, 1)]
        void Nv12(uint3 id : SV_DispatchThreadID)
        {
            uint qw = W / 4;
            if (id.x >= qw || id.y >= H / 2) return;
            uint x0 = id.x * 4, y0 = id.y * 2;
            uint i0 = y0 * W + x0, i1 = i0 + W;
            uint3 t[4], u[4];
            [unroll] for (uint k = 0; k < 4; k++) { t[k] = Unpack(In0[i0 + k]); u[k] = Unpack(In0[i1 + k]); }
            uint y0w = 0, y1w = 0, uv = 0;
            [unroll] for (uint k = 0; k < 4; k++)
            {
                y0w |= (uint)LumaOf(t[k]) << (k * 8);
                y1w |= (uint)LumaOf(u[k]) << (k * 8);
            }
            [unroll] for (uint j = 0; j < 2; j++)
            {
                uint3 s = t[2 * j] + t[2 * j + 1] + u[2 * j] + u[2 * j + 1];
                int bb = (int)((s.x + 2) >> 2), gg = (int)((s.y + 2) >> 2), rr = (int)((s.z + 2) >> 2);
                uint cb = ClampU(((-38 * rr - 74 * gg + 112 * bb + 128) >> 8) + 128);
                uint cr = ClampU(((112 * rr - 94 * gg - 18 * bb + 128) >> 8) + 128);
                uv |= (cb | (cr << 8)) << (j * 16);
            }
            Out0[i0 / 4] = y0w;
            Out0[i1 / 4] = y1w;
            Out0[(W * H + y0 / 2 * W + x0) / 4] = uv;
        }
        """;
}
