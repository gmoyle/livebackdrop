using System.Diagnostics;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Decodes any input FFmpeg understands by running ffmpeg as a child process
/// and reading raw BGRA frames from its stdout. Running the decoder out of
/// process means a misbehaving camera or codec can never crash the app, and
/// killing it is always a clean way to give up on a stalled stream.
/// </summary>
public sealed class FfmpegFrameSource : IFrameSource
{
    private readonly string _ffmpeg;
    private readonly IReadOnlyList<string> _args;
    private readonly int _width, _height;
    private Process? _process;
    private readonly Queue<string> _stderrTail = new();

    public string Description { get; }

    public FfmpegFrameSource(string ffmpegPath, IReadOnlyList<string> arguments, int width, int height, string description)
    {
        _ffmpeg = ffmpegPath;
        _args = arguments;
        _width = width;
        _height = height;
        Description = description;
    }

    public async Task RunAsync(FrameCallback onFrame, CancellationToken cancellationToken)
    {
        var args = _args.ToList();
        int input = args.IndexOf("-i") + 1;
        bool gotFrame = false;
        FrameCallback seen = f => { gotFrame = true; onFrame(f); };
        try
        {
            await OpenAsync(args, input, seen, () => gotFrame, cancellationToken).ConfigureAwait(false);
        }
        catch (FrameSourceException ex) when (!gotFrame && input > 0 && input < args.Count
                                              && (ex.Message.Contains("Invalid data found", StringComparison.OrdinalIgnoreCase)
                                                  || ex.Message.Contains("404 Not Found", StringComparison.OrdinalIgnoreCase)))
        {
            // Not video, or nothing there. If the camera has a web page, the video is somewhere behind it.
            if (await StreamFinder.FindAsync(args[input], cancellationToken).ConfigureAwait(false) is not { } video) throw;
            args[input] = video;
            await OpenAsync(args, input, seen, () => gotFrame, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>How many times a public stream that turns ffmpeg away ("403 Forbidden") is asked again before that counts.</summary>
    public const int RefusalTries = 5;

    /// <summary>
    /// Some public video servers (Caltrans' traffic cameras, for one) turn away a share of new viewers
    /// at random and let the next one in, so a refusal before the first picture is tried again a few
    /// times. Not for a camera at home or one with a sign-in: there "Forbidden" means the password.
    /// </summary>
    private async Task OpenAsync(List<string> args, int input, FrameCallback onFrame, Func<bool> gotFrame, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await RunAsync(args, onFrame, ct).ConfigureAwait(false);
                return;
            }
            catch (FrameSourceException ex) when (!gotFrame() && attempt < RefusalTries && input > 0 && input < args.Count
                                                  && ex.Message.Contains("403 Forbidden", StringComparison.OrdinalIgnoreCase)
                                                  && Uri.TryCreate(args[input], UriKind.Absolute, out var u) && u.UserInfo.Length == 0 && StreamFinder.IsPublic(u))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task RunAsync(List<string> args, FrameCallback onFrame, CancellationToken cancellationToken)
    {
        lock (_stderrTail) _stderrTail.Clear();
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        FfmpegLocator.PrepareEnvironment(psi); // HTTPS streams on the Mac
        // An HLS stream with several quality levels: give ffmpeg one, or the first picture can take
        // longer than a stream is allowed (ffmpeg would open and sample every level first).
        int input = args.IndexOf("-i") + 1;
        if (input > 0 && input < args.Count && HlsVariants.LooksLikeHls(args[input], out _))
            args[input] = await HlsVariants.ChooseAsync(args[input], _height, cancellationToken).ConfigureAwait(false);
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process p;
        try
        {
            p = Process.Start(psi) ?? throw new FrameSourceException("ffmpeg did not start.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new FrameSourceException($"Could not start ffmpeg at '{_ffmpeg}': {ex.Message}", ex);
        }
        _process = p;

        p.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            lock (_stderrTail)
            {
                _stderrTail.Enqueue(e.Data);
                while (_stderrTail.Count > 8) _stderrTail.Dequeue();
            }
        };
        p.BeginErrorReadLine();

        using var reg = cancellationToken.Register(Kill);
        var frame = new Frame(_width, _height);
        var stream = p.StandardOutput.BaseStream;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await ReadFullyAsync(stream, frame.Data, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;                  // clean end of stream
                if (read < frame.Data.Length) break;   // truncated final frame: treat as end
                frame.TimestampMs = Environment.TickCount64;
                onFrame(frame);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            Kill();
        }

        if (cancellationToken.IsCancellationRequested) return;

        try { await p.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (TimeoutException) { }

        string tail;
        lock (_stderrTail) tail = string.Join(" | ", _stderrTail);
        if (p.HasExited && p.ExitCode != 0)
            throw new FrameSourceException(string.IsNullOrEmpty(tail) ? $"ffmpeg exited with code {p.ExitCode}." : Sources.FfmpegArguments.Redact(tail));
        // Exit code 0 = the input simply ended.
    }

    private static async Task<int> ReadFullyAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await s.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private void Kill()
    {
        try
        {
            var p = _process;
            if (p is not null && !p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        Kill();
        _process?.Dispose();
        _process = null;
    }
}
