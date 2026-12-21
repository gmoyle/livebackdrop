using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Tests;

public class CleanPlateTests
{
    private const int W = 320, H = 180;

    /// <summary>A "room": smooth colour gradients plus a few objects, so it isn't flat.</summary>
    private static Frame Room()
    {
        var f = new Frame(W, H);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4;
                f.Data[o] = (byte)(90 + x / 8);          // B
                f.Data[o + 1] = (byte)(110 + y / 6);     // G
                f.Data[o + 2] = (byte)(140 + (x + y) / 12); // R
                f.Data[o + 3] = 255;
                if (x > 250 && x < 290 && y > 30 && y < 90) // a lamp
                { f.Data[o] = 40; f.Data[o + 1] = 180; f.Data[o + 2] = 230; }
            }
        return f;
    }

    private static void Rect(Frame f, int x0, int y0, int x1, int y1, Func<byte, byte, byte, (byte, byte, byte)> paint)
    {
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int o = (y * f.Width + x) * 4;
                var (b, g, r) = paint(f.Data[o], f.Data[o + 1], f.Data[o + 2]);
                f.Data[o] = b; f.Data[o + 1] = g; f.Data[o + 2] = r;
            }
    }

    private static CleanPlate PlateOf(Frame room, int frames = 10, int noise = 2)
    {
        var rnd = new Random(1);
        var b = new CleanPlateBuilder(W, H);
        for (int i = 0; i < frames; i++)
        {
            var f = room.Clone();
            for (int k = 0; k < f.Data.Length; k++)
                if (k % 4 != 3) f.Data[k] = (byte)Math.Clamp(f.Data[k] + rnd.Next(-noise, noise + 1), 0, 255);
            b.Add(f);
        }
        return b.Build();
    }

    private static double Mean(AlphaMask m, int x0, int y0, int x1, int y1)
    {
        double s = 0; int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) { s += m.Data[y * m.Width + x]; n++; }
        return s / n;
    }

    [Fact]
    public void Builder_averages_frames_and_measures_flicker()
    {
        var room = Room();
        var plate = PlateOf(room);
        int o = (50 * W + 50) * 4;
        Assert.InRange(plate.Image.Data[o + 1], room.Data[o + 1] - 1, room.Data[o + 1] + 1);
        Assert.InRange(plate.Noise.Data[50 * W + 50], 0, 4);
        Assert.True(plate.MovingFraction < 0.01);
    }

    [Fact]
    public void Movement_during_capture_is_reported()
    {
        var b = new CleanPlateBuilder(W, H);
        for (int i = 0; i < 10; i++)
        {
            var f = Room();
            if (i % 2 == 0) Rect(f, 0, 0, W / 2, H, (_, _, _) => (0, 0, 0)); // someone walking through
            b.Add(f);
        }
        Assert.True(b.Build().MovingFraction > 0.4);
    }

    [Fact]
    public void Saves_and_loads()
    {
        var plate = PlateOf(Room());
        var path = Path.Combine(Path.GetTempPath(), $"lb-plate-{Guid.NewGuid():N}.plate");
        try
        {
            plate.Save(path);
            var back = CleanPlate.Load(path);
            Assert.Equal(plate.Image.Data, back.Image.Data);
            Assert.Equal(plate.Noise.Data, back.Noise.Data);
            Assert.Equal(plate.CapturedUtc, back.CapturedUtc);
            Assert.Equal(plate.Id, back.Id);
            Assert.Equal(plate.Name, back.Name);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Store_keeps_several_pictures_per_camera_and_skips_damaged_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"lb-plates-{Guid.NewGuid():N}");
        var store = new CleanPlateStore(dir);
        try
        {
            Assert.Empty(store.LoadAll("cam1"));
            var day = PlateOf(Room()); day.Name = "Afternoon";
            var night = PlateOf(Room()); night.Name = "Night";
            store.Save("cam1", day);
            store.Save("cam1", night);
            store.Save("cam2", PlateOf(Room()));
            File.WriteAllText(Path.Combine(store.FolderFor("cam1"), "junk.plate"), "junk");

            var all = store.LoadAll("cam1");
            Assert.Equal(new[] { "Afternoon", "Night" }, all.Select(p => p.Name).OrderBy(n => n));
            Assert.Single(store.LoadAll("cam2"));

            store.Rename("cam1", night.Id, "Lamp on");
            Assert.Contains(store.LoadAll("cam1"), p => p.Name == "Lamp on");
            store.Delete("cam1", day.Id);
            Assert.Equal("Lamp on", Assert.Single(store.LoadAll("cam1")).Name);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Difference_finds_the_person_and_ignores_exposure_changes_and_shadows()
    {
        var room = Room();
        var plate = PlateOf(room);

        var live = room.Clone();
        Rect(live, 0, 0, W, H, (b, g, r) => ((byte)Math.Min(255, b * 1.2), (byte)Math.Min(255, g * 1.2), (byte)Math.Min(255, r * 1.2))); // auto-exposure brightened
        Rect(live, 100, 40, 180, 180, (_, _, _) => (60, 70, 160));                                      // person (reddish jumper)
        Rect(live, 180, 60, 230, 180, (b, g, r) => ((byte)(b * 0.7), (byte)(g * 0.7), (byte)(r * 0.7))); // their soft shadow on the wall

        var keyer = new PlateKeyer();
        var diff = new AlphaMask(W, H);
        for (int i = 0; i < 6; i++) keyer.ComputeDifference(live, plate, diff, tolerance: 40); // gains settle over a few frames

        { var v = Mean(diff, 110, 50, 170, 170); Assert.True(v > 240, $"person: {v:0.0}"); }
        { var v = Mean(diff, 10, 10, 90, 170); Assert.True(v < 15, $"background after exposure change: {v:0.0}"); }
        { var v = Mean(diff, 190, 70, 220, 170); Assert.True(v < 30, $"shadow: {v:0.0}"); }
        { var v = Mean(diff, 255, 35, 285, 85); Assert.True(v < 15, $"lamp: {v:0.0}"); }
    }

    [Fact]
    public void Fusion_removes_AI_mistakes_in_the_room_and_restores_missed_parts_of_the_person()
    {
        var room = Room();
        var plate = PlateOf(room);
        var live = room.Clone();
        Rect(live, 100, 40, 180, 180, (_, _, _) => (60, 70, 160)); // body
        Rect(live, 180, 100, 205, 120, (_, _, _) => (90, 120, 200)); // hand held out to the side
        // The body's middle happens to match the wall exactly (shirt the colour of the wall).
        for (int y = 90; y < 150; y++)
            for (int x = 120; x < 160; x++)
            {
                int o = (y * W + x) * 4;
                Array.Copy(room.Data, o, live.Data, o, 4);
            }

        // AI: the body, but it missed the hand and mistook the lamp for a person.
        var ai = new AlphaMask(W, H);
        for (int y = 40; y < 180; y++) for (int x = 100; x < 180; x++) ai.Data[y * W + x] = 255;
        for (int y = 30; y < 90; y++) for (int x = 251; x < 290; x++) ai.Data[y * W + x] = 255;

        var keyer = new PlateKeyer();
        var diff = new AlphaMask(W, H);
        keyer.ComputeDifference(live, plate, diff, 40);
        { var dv = Mean(diff, 183, 103, 202, 117); Assert.True(dv > 200, $"hand differs: {dv:0.0}"); }
        keyer.Fuse(ai, diff, strength: 90, aiAvailable: true);

        { var v = Mean(ai, 255, 35, 285, 85); Assert.True(v < 40, $"lamp removed: {v:0.0}"); }
        { var v = Mean(ai, 183, 103, 202, 117); Assert.True(v > 150, $"hand restored: {v:0.0}"); }
        { var v = Mean(ai, 125, 95, 155, 145); Assert.True(v > 200, $"wall-coloured shirt kept: {v:0.0}"); }
        { var v = Mean(ai, 10, 10, 60, 170); Assert.True(v < 5, $"background stays background: {v:0.0}"); }
    }

    [Fact]
    public void Without_AI_the_difference_is_the_mask()
    {
        var plate = PlateOf(Room());
        var live = Room();
        Rect(live, 100, 40, 180, 180, (_, _, _) => (60, 70, 160));
        var keyer = new PlateKeyer();
        var diff = new AlphaMask(W, H);
        keyer.ComputeDifference(live, plate, diff, 40);
        var mask = new AlphaMask(W, H);
        mask.Fill(255); // what the pass-through segmenter gives
        keyer.Fuse(mask, diff, 80, aiAvailable: false);
        Assert.Equal(diff.Data, mask.Data);
    }

    [Fact]
    public void Matcher_scores_the_room_and_ignores_exposure_and_the_person()
    {
        var plate = PlateOf(Room());
        Assert.InRange(PlateMatcher.Score(Room(), plate, null, false, 40), 0, 0.02);

        var brighter = Room();
        Rect(brighter, 0, 0, W, H, (b, g, r) => ((byte)Math.Min(255, b * 1.25), (byte)Math.Min(255, g * 1.25), (byte)Math.Min(255, r * 1.25)));
        Assert.InRange(PlateMatcher.Score(brighter, plate, null, false, 40), 0, 0.05);

        var moved = new Frame(W, H);
        moved.Fill(30, 200, 60);
        Assert.True(PlateMatcher.Score(moved, plate, null, false, 40) > 0.9);

        // Someone in view: with their cut-out, only the room is judged.
        var withPerson = Room();
        Rect(withPerson, 100, 40, 180, 180, (_, _, _) => (60, 70, 160));
        var cutout = new AlphaMask(W, H);
        for (int y = 40; y < 180; y++) for (int x = 100; x < 180; x++) cutout.Data[y * W + x] = 255;
        Assert.True(PlateMatcher.Score(withPerson, plate, null, false, 40) > 0.1);
        Assert.InRange(PlateMatcher.Score(withPerson, plate, cutout, false, 40), 0, 0.02);

        // Mirrored cut-out: the person is on the other side in mask coordinates.
        var mirrored = new AlphaMask(W, H);
        cutout.CopyTo(mirrored);
        mirrored.MirrorHorizontally();
        Assert.InRange(PlateMatcher.Score(withPerson, plate, mirrored, true, 40), 0, 0.02);
    }

    [Fact]
    public void Matcher_cannot_judge_when_the_person_fills_the_frame()
    {
        var plate = PlateOf(Room());
        var cutout = new AlphaMask(W, H);
        cutout.Fill(255);
        Assert.True(double.IsNaN(PlateMatcher.Score(Room(), plate, cutout, false, 40)));
    }

    [Fact]
    public void Agreement_is_intersection_over_union()
    {
        var a = new AlphaMask(100, 100);
        var b = new AlphaMask(100, 100);
        Assert.Equal(1.0, PlateMatcher.Agreement(a, b)); // nobody in either
        for (int i = 0; i < 5000; i++) a.Data[i] = 255;   // top half
        for (int i = 2500; i < 7500; i++) b.Data[i] = 255; // middle half
        Assert.InRange(PlateMatcher.Agreement(a, b), 0.32, 0.35); // 2500 / 7500
        a.CopyTo(b);
        Assert.Equal(1.0, PlateMatcher.Agreement(a, b));
    }

    [Fact]
    public void Resizing_keeps_the_picture()
    {
        var plate = PlateOf(Room());
        var big = plate.ResizedTo(640, 360);
        Assert.Equal(640, big.Width);
        int o = (100 * 640 + 100) * 4, so = (50 * W + 50) * 4;
        Assert.InRange(big.Image.Data[o + 1], plate.Image.Data[so + 1] - 2, plate.Image.Data[so + 1] + 2);
    }
}
