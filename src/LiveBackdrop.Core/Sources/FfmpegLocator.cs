namespace LiveBackdrop.Core.Sources;

/// <summary>Finds an ffmpeg executable: explicit path, next to the app, then PATH.</summary>
public static class FfmpegLocator
{
    public static string ExecutableName => OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    public static string? Find(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;

        foreach (var dir in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "ffmpeg") })
        {
            var p = Path.Combine(dir, ExecutableName);
            if (File.Exists(p)) return p;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim('"'), ExecutableName);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { /* bad PATH entry */ }
        }
        return null;
    }

    /// <summary>The certificates macOS trusts, as one file OpenSSL can read.</summary>
    public const string MacCertificates = "/etc/ssl/cert.pem";

    /// <summary>
    /// Prepares an ffmpeg process's environment. The ffmpeg LiveBackdrop bundles on the Mac uses
    /// OpenSSL, which doesn't read macOS's trusted certificates, so it turned down every HTTPS
    /// server ("certificate verify failed"). <c>-ca_file</c> isn't enough: HLS opens each playlist
    /// and segment on a new connection that doesn't inherit it. <c>SSL_CERT_FILE</c> reaches every
    /// connection. Nothing is changed when it's already set, on Windows, or when the file is missing.
    /// </summary>
    public static void PrepareEnvironment(System.Diagnostics.ProcessStartInfo psi, string certificates = MacCertificates)
    {
        if (OperatingSystem.IsWindows()) return;
        if (psi.Environment.ContainsKey("SSL_CERT_FILE") && !string.IsNullOrEmpty(psi.Environment["SSL_CERT_FILE"])) return;
        if (File.Exists(certificates)) psi.Environment["SSL_CERT_FILE"] = certificates;
    }
}
