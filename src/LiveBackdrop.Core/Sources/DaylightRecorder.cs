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
    private readonly string _ffmpeg, _output, _temp;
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
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y",
                         "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{_w}x{_h}", "-r", _fps.ToString(), "-i", "pipe:0",
                         "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
                         "-movflags", "+faststart", _temp })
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
            File.Move(_temp, _output, overwrite: true);
            ok = true;
            _log.Info($"Daylight recording saved ({written / _fps} s): {_output}");
        }
        catch (Exception ex)
        {
            _log.Warn("Daylight recording failed: " + ex.Message);
        }
        finally
        {
            try { if (_process is { HasExited: false }) _process.Kill(); } catch { }
            _process?.Dispose();
            if (!ok) try { File.Delete(_temp); } catch { }
            Succeeded = ok;
            IsFinished = true;
            if (!_cancelled) Finished?.Invoke(this, ok);
        }
    }

    public void Dispose()
    {
        if (!IsFinished) Cancel();
        _writer.Join(TimeSpan.FromSeconds(5));
        _queue.Dispose();
    }
}
