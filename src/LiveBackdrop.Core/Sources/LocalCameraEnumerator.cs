using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Sources;

/// <summary>Lists cameras attached to this computer.</summary>
public static partial class LocalCameraEnumerator
{
    public static async Task<IReadOnlyList<string>> ListAsync(string ffmpegPath, CancellationToken ct = default)
    {
        if (OperatingSystem.IsLinux())
        {
            return Directory.Exists("/dev")
                ? Directory.GetFiles("/dev", "video*").OrderBy(x => x, StringComparer.Ordinal).ToList()
                : Array.Empty<string>();
        }
        if (!OperatingSystem.IsWindows()) return Array.Empty<string>();

        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        foreach (var a in FfmpegArguments.ListWindowsDevices()) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync(ct);
        _ = p.StandardOutput.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return ParseDshowListing(await stderr.ConfigureAwait(false));
    }

    /// <summary>
    /// Parses <c>ffmpeg -list_devices true -f dshow -i dummy</c> output. Handles
    /// both the modern format (<c>"Name" (video)</c>) and the older one with
    /// "DirectShow video devices" / "audio devices" section headers. Skips
    /// alternative names and our own output device.
    /// </summary>
    public static IReadOnlyList<string> ParseDshowListing(string output)
    {
        var result = new List<string>();
        bool inVideoSection = false, sawTaggedLines = false;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Contains("Alternative name", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.Contains("DirectShow video devices", StringComparison.OrdinalIgnoreCase)) { inVideoSection = true; continue; }
            if (line.Contains("DirectShow audio devices", StringComparison.OrdinalIgnoreCase)) { inVideoSection = false; continue; }

            var tagged = TaggedDevice().Match(line);
            if (tagged.Success)
            {
                sawTaggedLines = true;
                if (tagged.Groups[2].Value.Contains("video", StringComparison.OrdinalIgnoreCase)) Add(tagged.Groups[1].Value);
                continue;
            }

            if (!sawTaggedLines && inVideoSection)
            {
                var plain = PlainDevice().Match(line);
                if (plain.Success) Add(plain.Groups[1].Value);
            }
        }
        return result;

        void Add(string name)
        {
            if (FfmpegArguments.OwnOutputDeviceNames.Any(n => name.Equals(n, StringComparison.OrdinalIgnoreCase))) return;
            if (!result.Contains(name)) result.Add(name);
        }
    }

    [GeneratedRegex("\"([^\"]+)\"\\s*\\(([^)]*)\\)")]
    private static partial Regex TaggedDevice();

    [GeneratedRegex("\\]\\s+\"([^\"]+)\"\\s*$")]
    private static partial Regex PlainDevice();
}
