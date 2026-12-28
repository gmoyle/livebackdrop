using System.Collections.Concurrent;
using System.Diagnostics;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Records a short clip of the live background (about 40 s at 15 fps) to an
/// H.264 file with ffmpeg, to be played on a loop at night ("always
/// daylight"). Frames are offered from the render thread and copied into a
/// small queue; a writer thread feeds ffmpeg, so a slow disk never stalls
/// the output. The file appears under its final name only when complete.
/// </summary>
public sealed class DaylightRecorder : IDisposable
{
    private readonly string _ffmpeg, _output, _temp, _rawTemp;
    private readonly int _w, _h, _fps, _frames;
    private readonly ILogger _log;
    private readonly BlockingCollection<Frame> _queue = new(boundedCapacity: 30);
    private readonly ConcurrentBag<Frame> _spare = new();
    private readonly Thread _writer;
    private long _nextMs = long.MinValue;
    private int _offered;
    private volatile bool _cancelled;
    private Process? _process;

    public string OutputPath => _output;
    public bool IsFinished { get; private set; }
    public bool Succeeded { get; private set; }

    /// <summary>Raised on the writer thread when the file is complete (true) or recording failed (false).</summary>
    public event Action<DaylightRecorder, bool>? Finished;

    public DaylightRecorder(string ffmpegPath, string outputPath, int width, int height, ILogger? log = null, int fps = 15, int seconds = 40)
    {
        _ffmpeg = ffmpegPath;
        _output = outputPath;
        _temp = outputPath + ".part.mp4";
        _rawTemp = outputPath + ".raw.mp4";
        _w = width;
        _h = height;
        _fps = fps;
        _frames = fps * seconds;
        _log = log ?? NullLogger.Instance;
        _writer = new Thread(Write) { IsBackground = true, Name = "Daylight recorder" };
        _writer.Start();
    }

    /// <summary>Hands a live background frame over; only every 1/fps second is kept.</summary>
    public void Offer(Frame frame, long nowMs)
    {
        if (_cancelled || IsFinished || _offered >= _frames) return;
        if (frame.Width != _w || frame.Height != _h) return;
        if (nowMs < _nextMs) return;
        _nextMs = Math.Max(_nextMs + 1000 / _fps, nowMs - 1000 / _fps);
        if (!_spare.TryTake(out var copy)) copy = new Frame(_w, _h);
        frame.CopyTo(copy);
        if (_queue.TryAdd(copy)) { if (++_offered >= _frames) _queue.CompleteAdding(); }
        else _spare.Add(copy); // ffmpeg is behind: skip this one
    }

    public void Cancel()
    {
        _cancelled = true;
        _queue.CompleteAdding();
    }

    private void Write()
    {
        bool ok = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_output)!);
            var psi = new ProcessStartInfo(_ffmpeg)
            {
                RedirectStandardInput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            FfmpegLocator.PrepareEnvironment(psi); // the background may be an HTTPS stream
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y",
                         "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{_w}x{_h}", "-r", _fps.ToString(), "-i", "pipe:0",
                         "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p",
                         "-movflags", "+faststart", _rawTemp })
                psi.ArgumentList.Add(a);
            _process = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg didn't start.");
            var errors = _process.StandardError.ReadToEndAsync();
            var stdin = _process.StandardInput.BaseStream;
            int written = 0;
            foreach (var f in _queue.GetConsumingEnumerable())
            {
                if (_cancelled) break;
                stdin.Write(f.Data, 0, f.Data.Length);
                _spare.Add(f);
                written++;
            }
            stdin.Close();
            if (!_process.WaitForExit(60_000)) _process.Kill();
            if (_cancelled) { _log.Info("Daylight recording cancelled"); return; }
            if (_process.ExitCode != 0 || written < _fps * 5)
                throw new InvalidOperationException($"ffmpeg exited with {_process.ExitCode}: {errors.Result.Trim()}");
            double seconds = written / (double)_fps;
            // Second pass: the end cross-fades into the start, so the loop has no jump.
            if (seconds >= 3 * CrossfadeSeconds && !_cancelled && MakeSeamless(_rawTemp, _temp, seconds))
                File.Delete(_rawTemp);
            else File.Move(_rawTemp, _temp, overwrite: true);
            if (_cancelled) { _log.Info("Daylight recording cancelled"); return; }
            File.Move(_temp, _output, overwrite: true);
            ok = true;
            _log.Info($"Daylight recording saved ({seconds:0} s): {_output}");
        }
        catch (Exception ex)
        {
            _log.Warn("Daylight recording failed: " + ex.Message);
        }
        finally
        {
            try { if (_process is { HasExited: false }) _process.Kill(); } catch { }
            _process?.Dispose();
            if (!ok) { try { File.Delete(_temp); } catch { } }
            try { File.Delete(_rawTemp); } catch { }
            Succeeded = ok;
            IsFinished = true;
            if (!_cancelled) Finished?.Invoke(this, ok);
        }
    }

    /// <summary>How long the end of the recording fades into its start.</summary>
    public const double CrossfadeSeconds = 2;

    /// <summary>
    /// Re-encodes <paramref name="input"/> (length <paramref name="seconds"/>) so it loops without a jump:
    /// it starts <see cref="CrossfadeSeconds"/> in, and its last seconds fade into the first ones,
    /// so the final frame is the one just before the first. The result is that much shorter.
    /// </summary>
    private bool MakeSeamless(string input, string output, double seconds)
    {
        var d = CrossfadeSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var offset = (seconds - 2 * CrossfadeSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var graph = $"[0:v]split[a][b];[a]trim=0:{d},setpts=PTS-STARTPTS[head];[b]trim={d},setpts=PTS-STARTPTS[body];" +
                    $"[body][head]xfade=transition=fade:duration={d}:offset={offset},format=yuv420p[v]";
        var psi = new ProcessStartInfo(_ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", input, "-filter_complex", graph, "-map", "[v]",
                     "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-movflags", "+faststart", output })
            psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg didn't start.");
            _process = p;
            var errors = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { p.Kill(); throw new TimeoutException("took too long"); }
            if (p.ExitCode != 0) throw new InvalidOperationException(errors.Result.Trim());
            return true;
        }
        catch (Exception ex)
        {
            _log.Warn("Couldn't make the daylight loop seamless; keeping it as recorded: " + ex.Message);
            try { File.Delete(output); } catch { }
            return false;
        }
        finally { _process = null; }
    }

    public void Dispose()
    {
        if (!IsFinished) Cancel();
        _writer.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
    }
}
