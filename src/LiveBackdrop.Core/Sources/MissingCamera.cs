namespace LiveBackdrop.Core.Sources;

/// <summary>Why no camera shows up on a Windows PC, in plain words with what to do, from what Windows says about it.</summary>
public static class MissingCamera
{
    /// <param name="Working">Windows has it switched on and its driver running.</param>
    public sealed record Device(string Name, bool Working);

    public const string PrivacyPlace = "Settings › Privacy & security › Camera (Privacy › Camera on Windows 10)";

    /// <param name="blocked">Windows' privacy settings keep desktop apps from the camera.</param>
    /// <param name="devices">The cameras Windows knows, whether or not apps can use them.</param>
    public static string Why(bool blocked, IReadOnlyList<Device> devices)
    {
        if (blocked)
            return $"Windows is keeping apps away from the camera. In Windows' {PrivacyPlace}, turn on camera access and “Let desktop apps access your camera”.";
        if (devices.FirstOrDefault(d => !d.Working) is { } off && !devices.Any(d => d.Working))
            return $"Windows has a camera, {off.Name}, but it's turned off or its driver isn't working. Look for it under Cameras in Device Manager, and run Windows Update.";
        if (devices.Count > 0)
            return $"Windows has a camera, {devices.First(d => d.Working).Name}, but doesn't offer it to LiveBackdrop. Restart the PC, then use Request help in Settings › General if it's still missing.";
        return "Windows doesn't see a camera on this PC. On a laptop, check for a camera cover, switch or key, and run Windows Update to get its driver.";
    }
}
