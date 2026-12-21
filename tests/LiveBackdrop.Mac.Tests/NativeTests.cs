using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Mac.Native;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac.Tests;

/// <summary>
/// The Swift layer, on a Mac with libLiveBackdropMac.dylib next to the tests
/// (CI copies it in). Elsewhere these pass without doing anything, except the
/// first one, which checks that a Mac never runs them without the library.
/// </summary>
public sealed class NativeTests
{
    [Fact]
    public void Native_layer_loads_on_a_mac_when_built()
    {
        bool built = File.Exists(Path.Combine(AppContext.BaseDirectory, "libLiveBackdropMac.dylib"));
        if (OperatingSystem.IsMacOS() && built) Assert.True(MacNative.Available, MacNative.LastError ?? "lb_version failed");
        if (!OperatingSystem.IsMacOS()) Assert.False(MacNative.Available);
    }

    [Fact]
    public void Lists_cameras_without_failing()
    {
        if (!MacNative.Available) return;
        var cams = MacCameras.List(); // CI runners have none; a Mac usually has one
        Assert.All(cams, c => Assert.False(string.IsNullOrEmpty(c.Id)));
    }

    [Fact]
    public void Vision_finds_nobody_in_an_empty_picture()
    {
        if (!MacNative.Available) return;
        using var seg = new VisionSegmenter(quality: 1, width: 384, aspect: 16 / 9.0, NullLogger.Instance);
        var frame = Frame.CreateDefaultBackdrop(640, 360);
        var mask = new AlphaMask(320, 180);
        seg.Segment(frame, mask);
        double mean = mask.Data.Average(b => (double)b);
        Assert.True(mean < 64, $"mean coverage {mean:0} in a picture with no one in it");
    }

    [Fact]
    public void Without_the_camera_extension_output_reports_it_missing()
    {
        if (!MacNative.Available) return;
        var cam = new MacVirtualCamera();
        Assert.True(cam.NeedsInstall); // nothing installs system extensions on a CI runner
        Assert.Equal(IntPtr.Zero, MacNative.lb_sink_open(MacVirtualCamera.Width, MacVirtualCamera.Height, 30));
    }

    [Fact]
    public void Hotkeys_register_and_unregister()
    {
        if (!MacNative.Available) return;
        // ⌃⌥⇧F12: unlikely to be taken.
        Assert.Equal(0, MacNative.lb_hotkey_register(99, 0x6F, 0x1000 | 0x0800 | 0x0200));
        MacNative.lb_hotkey_unregister(99);
    }

    [Fact]
    public void Explains_why_the_camera_wasnt_added()
    {
        Assert.Contains("isn't signed", MacVirtualCamera.Explain("Missing entitlement com.apple.developer.system-extension.install"));
        Assert.Contains("Applications folder", MacVirtualCamera.Explain("App containing System Extension to be activated must be in /Applications folder"));
        Assert.StartsWith("macOS didn't add the camera: ", MacVirtualCamera.Explain("Something else"));
    }
}
