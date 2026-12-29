using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;
using Microsoft.Win32;
using Windows.Devices.Enumeration;

namespace LiveBackdrop.App.Platform;

/// <summary>
/// What Windows knows about this PC's cameras: the devices (also ones that are off or broken), what
/// apps are offered, and the privacy switches. For telling the user why a camera is missing, and for the report.
/// </summary>
public static class CameraCheck
{
    private const string CameraClass = "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}", Problem = "System.Devices.DeviceHasProblem", Present = "System.Devices.Present";
    private const string Consent = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

    /// <summary>The cameras Windows has, from Device Manager's list. Unplugged ones are left out.</summary>
    public static async Task<IReadOnlyList<MissingCamera.Device>> DevicesAsync()
    {
        var all = await DeviceInformation.FindAllAsync($"System.Devices.ClassGuid:=\"{CameraClass}\"", new[] { Problem, Present }, DeviceInformationKind.Device);
        return all.Where(d => d.Properties.TryGetValue(Present, out var p) && p is true)
            .Select(d => new MissingCamera.Device(d.Name, !(d.Properties.TryGetValue(Problem, out var bad) && bad is true))).ToList();
    }

    /// <summary>Each privacy switch and its value; "Deny" on any keeps desktop apps from the camera.</summary>
    public static IReadOnlyList<(string Name, string Value)> Privacy()
    {
        static string Read(RegistryKey root, string path, string name) { using var k = root.OpenSubKey(path); return k?.GetValue(name)?.ToString() ?? "not set"; }
        return new[]
        {
            ("Camera access for this PC", Read(Registry.LocalMachine, Consent, "Value")),
            ("Camera access for this user", Read(Registry.CurrentUser, Consent, "Value")),
            ("Camera access for desktop apps", Read(Registry.CurrentUser, Consent + @"\NonPackaged", "Value")),
            // Set by an organisation: 2 is "force deny".
            ("Camera policy", Read(Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsAccessCamera") == "2" ? "Deny" : "none"),
        };
    }

    private static string? _logged;

    public static bool Blocked() => Privacy().Any(p => p.Value.Equals("Deny", StringComparison.OrdinalIgnoreCase));

    /// <summary>Why the list of cameras is empty. Never throws.</summary>
    public static async Task<string> WhyNoneAsync(AppController app)
    {
        bool blocked = false;
        IReadOnlyList<MissingCamera.Device> devices = Array.Empty<MissingCamera.Device>();
        try { blocked = Blocked(); devices = await DevicesAsync(); }
        catch (Exception ex) { app.Log.Warn("Checking for cameras failed: " + ex.Message); }
        var why = MissingCamera.Why(blocked, devices);
        if (why != _logged) app.Log.Info("No camera to offer: " + (_logged = why)); // asked again each time the window comes back
        return why;
    }

    /// <summary>For the report: everything above, and what each of the two camera systems offers.</summary>
    public static async Task<IReadOnlyList<(string Name, string Value)>> ReportAsync(string? ffmpeg)
    {
        var lines = new List<(string, string)>();
        async Task Add(string name, Func<Task<string>> value)
        {
            try { lines.Add((name, await value().ConfigureAwait(false))); }
            catch (Exception ex) { lines.Add((name, "couldn't read: " + ex.Message)); }
        }
        static string List(IEnumerable<string> items) => string.Join(", ", items) is { Length: > 0 } s ? s : "none";
        await Add("Cameras in Device Manager", async () => List((await DevicesAsync().ConfigureAwait(false)).Select(d => d.Name + (d.Working ? "" : " (off or not working)")))).ConfigureAwait(false);
        await Add("Offered by Windows", async () => List((await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture)).Select(d => d.Name + (d.IsEnabled ? "" : " (disabled)")))).ConfigureAwait(false);
        await Add("Offered by DirectShow", async () => ffmpeg is null ? "ffmpeg not found" : List(await LocalCameraEnumerator.ListAsync(ffmpeg).ConfigureAwait(false))).ConfigureAwait(false);
        await Add("Privacy", () => { lines.AddRange(Privacy()); return Task.FromResult(Blocked() ? "camera blocked for desktop apps" : "camera allowed"); }).ConfigureAwait(false);
        return lines;
    }
}
