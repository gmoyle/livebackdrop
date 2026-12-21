namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// A "clean plate": what the camera sees with nobody in the frame. The keyer
/// compares live frames with it, so anything that still looks like the empty
/// room can be treated as background with confidence.
/// </summary>
public sealed class CleanPlate
{
    /// <summary>Average of the captured frames, in the camera's own orientation (not mirrored).</summary>
    public Frame Image { get; }

    /// <summary>
    /// How much each pixel flickered while capturing (standard deviation of
    /// brightness, 0-255). Sensor noise, a TV or a swaying plant score high, and
    /// the keyer is more tolerant there.
    /// </summary>
    public AlphaMask Noise { get; }

    public DateTime CapturedUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Stable id, also the file name.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>What the user called it ("Daytime", "Lamp on"…).</summary>
    public string Name { get; set; } = "Empty room";

    /// <summary>Fraction of the picture that changed a lot during capture (someone still in shot, a door opening…).</summary>
    public double MovingFraction { get; init; }

    public CleanPlate(Frame image, AlphaMask noise)
    {
        if (image.Width != noise.Width || image.Height != noise.Height) throw new ArgumentException("Image and noise sizes differ.");
        Image = image;
        Noise = noise;
    }

    public int Width => Image.Width;
    public int Height => Image.Height;

    /// <summary>The same plate at another size (same framing as the pipeline's cover-and-crop).</summary>
    public CleanPlate ResizedTo(int width, int height)
    {
        if (width == Width && height == Height) return this;
        var img = new Frame(width, height);
        FrameScaler.CoverInto(Image.Data, Width, Height, Image.Stride, img);
        var noise = new AlphaMask(width, height);
        AlphaMask.Resize(Noise, noise);
        return new CleanPlate(img, noise) { CapturedUtc = CapturedUtc, MovingFraction = MovingFraction, Id = Id, Name = Name };
    }

    // ---- Persistence ----------------------------------------------------

    private const uint Magic = 0x32504C42; // "BLP2"

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var w = new BinaryWriter(File.Create(tmp)))
        {
            w.Write(Magic);
            w.Write(Id);
            w.Write(Name);
            w.Write(Width);
            w.Write(Height);
            w.Write(CapturedUtc.ToBinary());
            w.Write(MovingFraction);
            w.Write(Image.Data);
            w.Write(Noise.Data);
        }
        File.Move(tmp, path, overwrite: true);
    }

    public static CleanPlate Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (r.ReadUInt32() != Magic) throw new InvalidDataException("Not a LiveBackdrop clean plate.");
        string id = r.ReadString(), name = r.ReadString();
        int w = r.ReadInt32(), h = r.ReadInt32();
        if (w <= 0 || h <= 0 || w > 8192 || h > 8192) throw new InvalidDataException("Bad clean plate size.");
        var captured = DateTime.FromBinary(r.ReadInt64());
        double moving = r.ReadDouble();
        var img = new Frame(w, h);
        var noise = new AlphaMask(w, h);
        if (r.Read(img.Data, 0, img.Data.Length) != img.Data.Length || r.Read(noise.Data, 0, noise.Data.Length) != noise.Data.Length)
            throw new InvalidDataException("Clean plate file is truncated.");
        return new CleanPlate(img, noise) { CapturedUtc = captured, MovingFraction = moving, Id = id, Name = name };
    }
}

/// <summary>Averages frames of the empty room into a <see cref="CleanPlate"/>.</summary>
public sealed class CleanPlateBuilder
{
    private readonly int _w, _h;
    private readonly uint[] _sum;      // per channel B,G,R
    private readonly ulong[] _lumaSq;  // per pixel
    private readonly uint[] _luma;
    public int Count { get; private set; }

    public CleanPlateBuilder(int width, int height)
    {
        _w = width; _h = height;
        _sum = new uint[width * height * 3];
        _luma = new uint[width * height];
        _lumaSq = new ulong[width * height];
    }

    public void Add(Frame f)
    {
        if (f.Width != _w || f.Height != _h) throw new ArgumentException("Frame size changed during capture.");
        var d = f.Data;
        Parallel.For(0, _h, y =>
        {
            int p = y * _w, o = p * 4, s = p * 3;
            for (int x = 0; x < _w; x++, p++, o += 4, s += 3)
            {
                byte b = d[o], g = d[o + 1], r = d[o + 2];
                _sum[s] += b; _sum[s + 1] += g; _sum[s + 2] += r;
                uint l = (uint)((29 * b + 150 * g + 77 * r) >> 8);
                _luma[p] += l;
                _lumaSq[p] += l * l;
            }
        });
        Count++;
    }

    public CleanPlate Build()
    {
        if (Count == 0) throw new InvalidOperationException("No frames were captured.");
        var img = new Frame(_w, _h);
        var noise = new AlphaMask(_w, _h);
        int n = Count, moving = 0;
        var d = img.Data;
        var nz = noise.Data;
        for (int p = 0; p < _w * _h; p++)
        {
            int s = p * 3, o = p * 4;
            d[o] = (byte)((_sum[s] + n / 2) / n);
            d[o + 1] = (byte)((_sum[s + 1] + n / 2) / n);
            d[o + 2] = (byte)((_sum[s + 2] + n / 2) / n);
            d[o + 3] = 255;
            double mean = _luma[p] / (double)n;
            double variance = Math.Max(0, _lumaSq[p] / (double)n - mean * mean);
            double sd = Math.Sqrt(variance);
            nz[p] = (byte)Math.Min(255, sd + 0.5);
            if (sd > 20) moving++;
        }
        return new CleanPlate(img, noise) { CapturedUtc = DateTime.UtcNow, MovingFraction = moving / (double)(_w * _h) };
    }
}

/// <summary>Clean plates on disk: any number per foreground camera, one folder each.</summary>
public sealed class CleanPlateStore
{
    public const int MaxPerCamera = 8;
    private readonly string _dir;
    public CleanPlateStore(string directory) => _dir = directory;

    private static string Safe(string id) => new(id.Where(char.IsLetterOrDigit).ToArray());

    public string FolderFor(string cameraId) => Path.Combine(_dir, Safe(cameraId));

    /// <summary>All readable plates for a camera, oldest first. Damaged files are skipped.</summary>
    public IReadOnlyList<CleanPlate> LoadAll(string? cameraId)
    {
        if (string.IsNullOrEmpty(cameraId)) return Array.Empty<CleanPlate>();
        var folder = FolderFor(cameraId);
        if (!Directory.Exists(folder)) return Array.Empty<CleanPlate>();
        var result = new List<CleanPlate>();
        foreach (var file in Directory.GetFiles(folder, "*.plate"))
        {
            try { result.Add(CleanPlate.Load(file)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException) { }
        }
        return result.OrderBy(p => p.CapturedUtc).ToList();
    }

    public void Save(string cameraId, CleanPlate plate) => plate.Save(Path.Combine(FolderFor(cameraId), Safe(plate.Id) + ".plate"));

    public void Delete(string cameraId, string plateId)
    {
        var path = Path.Combine(FolderFor(cameraId), Safe(plateId) + ".plate");
        if (File.Exists(path)) File.Delete(path);
    }

    public void Rename(string cameraId, string plateId, string name)
    {
        var plate = LoadAll(cameraId).FirstOrDefault(p => p.Id == plateId) ?? throw new FileNotFoundException("That empty-room picture no longer exists.");
        plate.Name = name;
        Save(cameraId, plate);
    }
}
