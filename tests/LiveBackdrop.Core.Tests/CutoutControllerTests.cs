using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;

namespace LiveBackdrop.Core.Tests;

public class CutoutControllerTests
{
    /// <summary>Runs frames 33 ms apart, reporting the given match and agreement like the pipeline does.</summary>
    private static (int aiRuns, CutoutMethod method) Run(CutoutController c, ref long now, int frames, double mismatch, double agreement,
        CutoutMode mode = CutoutMode.Automatic, bool havePlate = true, bool aiAvailable = true)
    {
        int ai = 0;
        for (int i = 0; i < frames; i++, now += 33)
        {
            if (now % 1000 < 33) c.ReportMatch(now, mismatch);
            var plan = c.Next(now, mode, havePlate, aiAvailable);
            if (plan.RunAi) ai++;
            if (plan.Measure) c.ReportAgreement(agreement);
        }
        return (ai, c.Method);
    }

    [Fact]
    public void Without_an_empty_room_picture_it_uses_the_AI()
    {
        var c = new CutoutController();
        long t = 0;
        var (ai, method) = Run(c, ref t, 60, 0, 1, havePlate: false);
        Assert.Equal(60, ai);
        Assert.Equal(CutoutMethod.AiOnly, method);
    }

    [Fact]
    public void Starts_combined_then_drops_the_AI_when_they_agree()
    {
        var c = new CutoutController();
        long t = 0;
        var first = c.Next(t, CutoutMode.Automatic, true, true);
        Assert.True(first.RunAi && first.UsePlate);
        Assert.Equal(CutoutMethod.AiAndEmptyRoom, c.Method);

        Run(c, ref t, 30, mismatch: 0.01, agreement: 0.97);
        Assert.Equal(CutoutMethod.EmptyRoomOnly, c.Method);

        // Ten seconds of empty-room-only: the AI runs only in short spot-check bursts.
        var (ai, method) = Run(c, ref t, 300, 0.01, 0.97);
        Assert.Equal(CutoutMethod.EmptyRoomOnly, method);
        Assert.InRange(ai, 4 * CutoutController.CheckFrames, 6 * CutoutController.CheckFrames);
    }

    [Fact]
    public void Keeps_the_AI_when_they_disagree()
    {
        var c = new CutoutController();
        long t = 0;
        var (ai, method) = Run(c, ref t, 300, 0.01, agreement: 0.8);
        Assert.Equal(300, ai);
        Assert.Equal(CutoutMethod.AiAndEmptyRoom, method);
    }

    [Fact]
    public void A_failed_spot_check_brings_the_AI_back()
    {
        var c = new CutoutController();
        long t = 0;
        Run(c, ref t, 30, 0.01, 0.97);
        Assert.Equal(CutoutMethod.EmptyRoomOnly, c.Method);
        Run(c, ref t, 90, 0.01, agreement: 0.7); // someone's holding something the empty room can't explain
        Assert.Equal(CutoutMethod.AiAndEmptyRoom, c.Method);
    }

    [Fact]
    public void A_drifting_room_brings_the_AI_back_at_once()
    {
        var c = new CutoutController();
        long t = 0;
        Run(c, ref t, 30, 0.01, 0.97);
        Assert.Equal(CutoutMethod.EmptyRoomOnly, c.Method);
        Run(c, ref t, 40, mismatch: 0.10, agreement: 0.97); // lights dimming
        Assert.Equal(CutoutMethod.AiAndEmptyRoom, c.Method);
        Assert.True(c.RoomMatches);
    }

    [Fact]
    public void A_room_that_no_longer_matches_falls_back_to_the_AI_and_recovers()
    {
        var c = new CutoutController();
        long t = 0;
        Run(c, ref t, 30, 0.01, 0.97);
        Run(c, ref t, 120, mismatch: 0.5, agreement: 0.2); // camera knocked
        Assert.False(c.RoomMatches);
        Assert.Equal(CutoutMethod.AiOnly, c.Method);

        Run(c, ref t, 120, mismatch: 0.02, agreement: 0.97); // put back (or a matching picture was added)
        Assert.True(c.RoomMatches);
        Assert.NotEqual(CutoutMethod.AiOnly, c.Method);
    }

    [Fact]
    public void A_brief_glitch_does_not_flip_the_decision()
    {
        var c = new CutoutController();
        long t = 0;
        Run(c, ref t, 30, 0.01, 0.97);
        c.ReportMatch(t, 0.6); // one bad reading (someone walked past)
        Run(c, ref t, 10, 0.01, 0.97);
        Assert.True(c.RoomMatches);
    }

    [Fact]
    public void Without_a_model_a_matching_room_uses_the_empty_room_alone()
    {
        var c = new CutoutController();
        long t = 0;
        var (ai, method) = Run(c, ref t, 30, 0.01, 1, aiAvailable: false);
        Assert.Equal(0, ai);
        Assert.Equal(CutoutMethod.EmptyRoomOnly, method);
    }

    [Theory]
    [InlineData(CutoutMode.AiOnly, true, false, CutoutMethod.AiOnly)]
    [InlineData(CutoutMode.AiAndEmptyRoom, true, true, CutoutMethod.AiAndEmptyRoom)]
    [InlineData(CutoutMode.EmptyRoomOnly, false, true, CutoutMethod.EmptyRoomOnly)]
    public void Fixed_modes_do_what_they_say(CutoutMode mode, bool runAi, bool usePlate, CutoutMethod method)
    {
        var c = new CutoutController();
        long t = 0;
        Run(c, ref t, 100, 0.01, 0.99, mode);
        var plan = c.Next(t, mode, true, true);
        Assert.Equal(runAi, plan.RunAi);
        Assert.Equal(usePlate, plan.UsePlate);
        Assert.Equal(method, c.Method);
    }
}

public class PlateLibraryTests
{
    private static CleanPlate At(DateTime local, string name = "x")
    {
        var p = new CleanPlate(new Frame(4, 4), new AlphaMask(4, 4)) { CapturedUtc = local.ToUniversalTime() };
        p.Name = name;
        return p;
    }

    private static DateTime Today(int hour) => DateTime.Today.AddHours(hour);

    [Theory]
    [InlineData(6, TimeOfDay.Morning)]
    [InlineData(12, TimeOfDay.Afternoon)]
    [InlineData(18, TimeOfDay.Evening)]
    [InlineData(23, TimeOfDay.Night)]
    [InlineData(3, TimeOfDay.Night)]
    public void Times_of_day(int hour, TimeOfDay expected) => Assert.Equal(expected, PlateLibrary.Of(Today(hour)));

    [Fact]
    public void Suggests_unique_names()
    {
        Assert.Equal("Evening", PlateLibrary.SuggestName(Array.Empty<CleanPlate>(), Today(19)));
        Assert.Equal("Evening 2", PlateLibrary.SuggestName(new[] { At(Today(18), "Evening") }, Today(19)));
    }

    [Fact]
    public void Asks_for_a_first_picture()
    {
        Assert.Equal(PlateLibrary.Reason.FirstPicture, PlateLibrary.ShouldOffer(Array.Empty<CleanPlate>(), Today(10), null, null));
    }

    [Fact]
    public void Asks_at_a_new_time_of_day_only_if_the_room_looks_different()
    {
        var lib = new[] { At(Today(10)) }; // a morning picture
        Assert.Null(PlateLibrary.ShouldOffer(lib, Today(19), bestMismatch: 0.02, null));   // evening looks the same: fine
        Assert.Equal(PlateLibrary.Reason.NewTimeOfDay, PlateLibrary.ShouldOffer(lib, Today(19), 0.11, null));
        Assert.Null(PlateLibrary.ShouldOffer(lib, Today(9), 0.11, null));                  // already have morning
        Assert.Null(PlateLibrary.ShouldOffer(lib, Today(19), null, null));                 // can't tell yet
    }

    [Fact]
    public void Asks_whenever_nothing_matches()
    {
        var lib = new[] { At(Today(10)), At(Today(19)) };
        Assert.Equal(PlateLibrary.Reason.RoomChanged, PlateLibrary.ShouldOffer(lib, Today(11), 0.4, null));
    }

    [Fact]
    public void Not_now_lasts_until_the_time_of_day_changes()
    {
        var lib = new[] { At(Today(10)) };
        var snooze = PlateLibrary.SnoozeEnd(Today(18));
        Assert.Equal(Today(21), snooze);
        Assert.Null(PlateLibrary.ShouldOffer(lib, Today(20), 0.3, snooze));
        Assert.NotNull(PlateLibrary.ShouldOffer(lib, Today(21).AddMinutes(1), 0.3, snooze));
        Assert.Equal(Today(5).AddDays(1), PlateLibrary.SnoozeEnd(Today(23)));
        Assert.Equal(Today(5), PlateLibrary.SnoozeEnd(Today(2)));
    }

    [Fact]
    public void Stops_asking_when_the_library_is_full()
    {
        var lib = Enumerable.Range(0, CleanPlateStore.MaxPerCamera).Select(i => At(Today(10))).ToArray();
        Assert.Null(PlateLibrary.ShouldOffer(lib, Today(19), 0.5, null));
    }
}
