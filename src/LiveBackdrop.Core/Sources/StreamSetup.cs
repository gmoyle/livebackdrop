using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Connects to a stream from just its address, so the add screen asks for nothing else until the
/// camera does. Works out by itself what it can (the transport; the video behind a web page, see
/// <see cref="StreamFinder"/>) and says when only the user can help: a sign-in, or another address.
/// Shared by the Mac and Windows apps.
/// </summary>
public static class StreamSetup
{
    public enum Outcome { Works, NeedsSignIn, WrongSignIn, Failed, Cancelled }

    /// <param name="Camera">The camera with the options that worked (or as it was given).</param>
    /// <param name="Message">What to tell the user.</param>
    /// <param name="Raw">The source's own words, for the log.</param>
    public sealed record Result(Outcome Outcome, CameraDefinition Camera, Frame? Picture, string Message, string Raw);

    private static readonly TimeSpan FirstTry = TimeSpan.FromSeconds(15), OtherTransport = TimeSpan.FromSeconds(10);

    public static async Task<Result> ConnectAsync(IFrameSourceFactory factory, CameraDefinition camera, string logPlace, CancellationToken ct = default)
    {
        var tried = camera;
        var probe = await CameraProbe.TestAsync(factory, tried, 640, 360, FirstTry, ct).ConfigureAwait(false);
        if (!probe.Success && !ct.IsCancellationRequested && camera.Kind == CameraKind.Rtsp && MayBeTransport(probe.Message))
        {
            // Most cameras want RTSP over TCP, a few only do UDP. Nobody should have to know which.
            var other = camera.Clone();
            other.RtspOverTcp = !camera.RtspOverTcp;
            var second = await CameraProbe.TestAsync(factory, other, 640, 360, OtherTransport, ct).ConfigureAwait(false);
            if (second.Success || WantsSignIn(second.Message)) (tried, probe) = (other, second);
        }

        if (probe.Success) return new(Outcome.Works, tried, probe.FirstFrame, probe.Message, probe.Message);
        if (ct.IsCancellationRequested) return new(Outcome.Cancelled, camera, null, "Cancelled.", probe.Message);
        // A website that turns programs away says "Forbidden" too. Asking for a password there would only mislead.
        if (camera.Kind == CameraKind.Http && string.IsNullOrEmpty(camera.Username) && SourceProblems.IsRefusal(probe.Message)
            && Uri.TryCreate(camera.Address, UriKind.Absolute, out var site) && StreamFinder.IsPublic(site))
            return new(Outcome.Failed, camera, null, SourceProblems.WebsiteRefuses + " Try another webcam, or the address of the video itself.", probe.Message);
        if (WantsSignIn(probe.Message))
            return string.IsNullOrEmpty(camera.Username)
                ? new(Outcome.NeedsSignIn, camera, null, "This camera asks for a user name and password.", probe.Message)
                : new(Outcome.WrongSignIn, camera, null, "The camera turned down that user name or password.", probe.Message);
        // Explain speaks to someone looking at a saved camera; here they're already editing it.
        var why = (SourceProblems.Explain(probe.Message, logPlace) ?? probe.Message).Replace("Use Edit… to check", "Check");
        return new(Outcome.Failed, camera, null, why, probe.Message);
    }

    /// <summary>
    /// Moves a sign-in typed inside the address (rtsp://me:secret@camera/live) to where it's kept
    /// encrypted. One entered separately wins.
    /// </summary>
    public static void TakeSignIn(CameraDefinition camera, ISecretProtector secrets)
    {
        if (!Uri.TryCreate(camera.Address, UriKind.Absolute, out var uri) || uri.UserInfo.Length == 0) return;
        int at = camera.Address.IndexOf(uri.UserInfo + "@", StringComparison.Ordinal);
        var parts = uri.UserInfo.Split(':', 2);
        if (at < 0 || parts[0].Length == 0) return;
        camera.Address = camera.Address.Remove(at, uri.UserInfo.Length + 1);
        if (!string.IsNullOrEmpty(camera.Username)) return;
        camera.Username = Uri.UnescapeDataString(parts[0]);
        camera.ProtectedPassword = parts.Length > 1 && parts[1].Length > 0 ? secrets.Protect(Uri.UnescapeDataString(parts[1])) : null;
    }

    private static bool WantsSignIn(string message) => Has(message, "Unauthorized", "authorization failed", "authentication failed", "Forbidden");

    /// <summary>Failures the other transport could cure. Not a refused connection or a camera that's off: that would only be a longer wait.</summary>
    private static bool MayBeTransport(string message) => Has(message, "461", "transport", "SETUP failed", "No picture within", "Invalid data found");

    private static bool Has(string message, params string[] words) => words.Any(w => message.Contains(w, StringComparison.OrdinalIgnoreCase));
}
