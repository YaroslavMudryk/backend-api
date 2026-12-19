using ModeSync.Domain.History;

namespace ModeSync.Tests.Unit.History;

public sealed class HistoryStatsTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    // 19.12.2026 12:00 за Києвом (UTC+2).
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset Local(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(2));

    [Fact]
    public void Outage_across_midnight_is_split_between_days_and_hours()
    {
        var stats = HistoryStats.Build([new HistoryPeriod<int>(Local(17, 23), Local(18, 1), 0)], 3, Now, Kyiv);

        Assert.Equal([new DateOnly(2026, 12, 17), new DateOnly(2026, 12, 18), new DateOnly(2026, 12, 19)], stats.Days.Select(d => d.Date));
        Assert.Equal([60, 60, 0], stats.Days.Select(d => d.Minutes));
        Assert.Equal([1, 0, 0], stats.Days.Select(d => d.Count));
        Assert.Equal((60, 60), (stats.Hours[23], stats.Hours[0]));
        Assert.Equal(new HistorySummary(1, 120, Math.Round(120 / (2 * 1440 + 720.0), 4), 120, 120), stats.Summary);
    }

    [Fact]
    public void Open_period_counts_until_now_and_old_part_is_cut_by_the_window()
    {
        var stats = HistoryStats.Build(
            [new HistoryPeriod<int>(Local(10, 8), Local(17, 2), 0), new HistoryPeriod<int>(Local(19, 11), null, 0)], 3, Now, Kyiv);

        Assert.Equal([120, 0, 60], stats.Days.Select(d => d.Minutes));
        Assert.Equal((2, 180, 120, 90), (stats.Summary.Count, stats.Summary.Minutes, stats.Summary.LongestMinutes, stats.Summary.AverageMinutes));
        Assert.Equal([1, 0, 1], stats.Days.Select(d => d.Count)); // що почалось до вікна — на першому дні: сума днів = підсумок
    }

    [Fact]
    public void Back_to_back_periods_merge_and_the_tag_is_combined()
    {
        var merged = HistoryStats.Merge(
            [new HistoryPeriod<string>(Local(18, 10), Local(18, 11), "Y"), new HistoryPeriod<string>(Local(18, 11), Local(18, 12), "R"),
             new HistoryPeriod<string>(Local(18, 14), Local(18, 15), "Y")],
            (a, b) => a == "R" || b == "R" ? "R" : "Y");

        Assert.Equal([(Local(18, 10), "R"), (Local(18, 14), "Y")], merged.Select(p => (p.Start, p.Tag)));
        Assert.Equal(Local(18, 12), merged[0].End);
    }
}
