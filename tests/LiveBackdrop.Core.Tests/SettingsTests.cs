using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Tests;

public class SettingsTests
{
    [Fact]
    public void Round_trips_and_normalises()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new SettingsStore(Path.Combine(dir.FullName, "settings.json"));
            var cam = new CameraDefinition { Name = "Garden", Kind = CameraKind.Rtsp, Address = "rtsp://x" };
            var s = new AppSettings
            {
                Cameras = { cam },
                BackgroundCameraId = cam.Id,
                ForegroundCameraId = "missing",
                BackgroundBlurPercent = 250,
                OutputWidth = 1281,
                BackgroundColor = new ColorAdjustment(Brightness: 10),
            };
            store.Save(s);
            var loaded = store.Load();
            Assert.Equal(cam.Id, loaded.BackgroundCameraId);
            Assert.Null(loaded.ForegroundCameraId);
            Assert.Equal(100, loaded.BackgroundBlurPercent);
            Assert.Equal(1280, loaded.OutputWidth);
            Assert.Equal(10, loaded.BackgroundColor.Brightness);
            Assert.Equal(CameraKind.Rtsp, loaded.Cameras[0].Kind);
            Assert.Contains("\"Rtsp\"", File.ReadAllText(store.FilePath)); // enums stored readably
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Old_settings_get_roles_and_the_fallback_becomes_the_backup()
    {
        // One list, as before roles: a Mac camera in use, a second webcam, a Wyze and an RTSP background.
        const string json = """
        {
          "SchemaVersion": 1,
          "Cameras": [
            { "Id": "me", "Name": "FaceTime HD", "Kind": "MacCamera", "Address": "a" },
            { "Id": "usb", "Name": "USB webcam", "Kind": "LocalDevice", "Address": "b" },
            { "Id": "yard", "Name": "Yard", "Kind": "Wyze", "Address": "wyze://c" },
            { "Id": "window", "Name": "Window webcam", "Kind": "MacCamera", "Address": "d" },
            { "Id": "street", "Name": "Street", "Kind": "Rtsp", "Address": "rtsp://e" }
          ],
          "ForegroundCameraId": "me",
          "BackgroundCameraId": "window",
          "FallbackImagePath": "/Users/x/Pictures/Beach.jpg"
        }
        """;
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        s.Normalize();

        Assert.Equal(new[] { "me", "usb" }, s.MainCameras.Select(c => c.Id));
        // A camera on this Mac that was the background stays a background.
        Assert.Equal(new[] { "yard", "window", "street", null }, s.Backgrounds.Select(c => c.Origin == "fallback" ? null : c.Id));
        Assert.Null(s.FallbackImagePath);
        var backup = Assert.Single(s.Cameras, c => c.IsBackup);
        Assert.Equal(("Beach", CameraKind.File, "/Users/x/Pictures/Beach.jpg"), (backup.Name, backup.Kind, backup.Address));
        Assert.Equal("/Users/x/Pictures/Beach.jpg", s.BackupPath);
        Assert.Equal("me", s.ForegroundCameraId);
        Assert.Equal("window", s.BackgroundCameraId);

        // Loading again changes nothing (no second backup).
        s.Normalize();
        Assert.Single(s.Cameras, c => c.IsBackup);
        Assert.Equal(6, s.Cameras.Count);
    }

    [Fact]
    public void Roles_are_kept_apart()
    {
        var main = new CameraDefinition { Id = "m", Kind = CameraKind.MacCamera, Role = SourceRole.Main, IsBackup = true };
        var a = new CameraDefinition { Id = "a", Kind = CameraKind.File, Role = SourceRole.Background, IsBackup = true };
        var b = new CameraDefinition { Id = "b", Kind = CameraKind.File, Role = SourceRole.Background, IsBackup = true };
        var s = new AppSettings
        {
            Cameras = { main, a, b },
            ForegroundCameraId = "a",     // a background can't be the main camera
            BackgroundCameraId = "m",     // and a main camera can't be the background
        };
        s.Normalize();
        Assert.False(main.IsBackup);
        Assert.True(a.IsBackup);
        Assert.False(b.IsBackup);          // one backup only
        Assert.Null(s.ForegroundCameraId);
        Assert.Null(s.BackgroundCameraId);

        s.BackgroundCameraId = "a";        // choosing the backup means "no other background"
        s.Normalize();
        Assert.Null(s.BackgroundCameraId);
    }

    [Theory]
    [InlineData(0, 420)]      // missing in older settings: the default
    [InlineData(100, 380)]    // too narrow for the controls
    [InlineData(700, 700)]
    [InlineData(5000, 1200)]
    public void Settings_panel_width_is_kept_in_range(int saved, int expected)
    {
        var s = new AppSettings { SettingsPanelWidth = saved };
        s.Normalize();
        Assert.Equal(expected, s.SettingsPanelWidth);
    }

    [Fact]
    public void Corrupt_file_yields_defaults_and_keeps_a_backup()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, "{ not json");
            var s = new SettingsStore(path).Load();
            Assert.Equal(0, s.BackgroundBlurPercent); // no blur unless asked for
            Assert.Single(Directory.GetFiles(dir.FullName, "settings.json.broken-*"));
        }
        finally { dir.Delete(true); }
    }
}
