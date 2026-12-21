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
    public void Corrupt_file_yields_defaults_and_keeps_a_backup()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            File.WriteAllText(path, "{ not json");
            var s = new SettingsStore(path).Load();
            Assert.Equal(15, s.BackgroundBlurPercent);
            Assert.Single(Directory.GetFiles(dir.FullName, "settings.json.broken-*"));
        }
        finally { dir.Delete(true); }
    }
}
