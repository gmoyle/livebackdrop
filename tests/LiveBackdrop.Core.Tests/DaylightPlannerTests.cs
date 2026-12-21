using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Tests;

public class DaylightPlannerTests
{
    private static readonly DateTime Day1 = new(2026, 6, 1, 7, 30, 0);

    [Fact]
    public void Scores_colourful_well_exposed_pictures_highest()
    {
        Assert.Equal(0, DaylightPlanner.Quality(luma: 40, chroma: 30));   // dim
        Assert.Equal(0, DaylightPlanner.Quality(luma: 120, chroma: 3));   // night vision (grey)
        double dull = DaylightPlanner.Quality(110, 14), sunny = DaylightPlanner.Quality(140, 35), blown = DaylightPlanner.Quality(245, 20);
        Assert.True(sunny > dull && sunny > blown);
    }

    [Fact]
    public void Records_at_the_first_good_light_whatever_the_time()
    {
        var s = new DaylightState();
        Assert.False(DaylightPlanner.ShouldRecord(s, 0, Day1));                  // not daylight
        Assert.True(DaylightPlanner.ShouldRecord(s, 0.4, Day1));                 // 7:30, an overcast morning: fine for a start
    }

    [Fact]
    public void Re_records_when_the_light_is_clearly_better_but_not_more_than_daily()
    {
        var s = new DaylightState(RecordedAt: Day1, RecordedQuality: 0.4, Best: 0.4, BestAt: Day1);
        var later = Day1.AddHours(5);
        s = DaylightPlanner.Observe(s, 0.8, later);
        Assert.False(DaylightPlanner.ShouldRecord(s, 0.8, later));               // same day
        var nextDay = Day1.AddDays(1).AddHours(5);
        Assert.True(DaylightPlanner.ShouldRecord(s, 0.78, nextDay));            // near the best and better than the clip
        Assert.False(DaylightPlanner.ShouldRecord(s, 0.42, nextDay));           // not better than what we have
    }

    [Fact]
    public void Refreshes_weekly_at_a_decent_moment()
    {
        var s = new DaylightState(RecordedAt: Day1, RecordedQuality: 0.8, Best: 0.8, BestAt: Day1);
        var week = Day1.AddDays(8);
        Assert.False(DaylightPlanner.ShouldRecord(s, 0.3, week));               // poor light: wait
        Assert.True(DaylightPlanner.ShouldRecord(s, 0.7, week));
    }

    [Fact]
    public void A_once_off_glorious_day_stops_setting_the_bar()
    {
        var s = new DaylightState(RecordedAt: Day1, RecordedQuality: 0.95, Best: 0.95, BestAt: Day1);
        var winter = Day1.AddDays(60);
        Assert.True(DaylightPlanner.FadedBest(s, winter) < 0.1);
        Assert.True(DaylightPlanner.ShouldRecord(s, 0.6, winter));             // the old clip is two months old; this is decent now
    }

    [Fact]
    public void Saves_and_loads()
    {
        var path = Path.Combine(Path.GetTempPath(), "lb-day-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var s = new DaylightState(Day1, 0.5, 0.7, Day1.AddHours(2));
            s.Save(path);
            Assert.Equal(s, DaylightState.Load(path));
            File.WriteAllText(path, "not json");
            Assert.Equal(new DaylightState(), DaylightState.Load(path));
        }
        finally { File.Delete(path); }
    }
}
