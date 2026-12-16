using ModeSync.Domain.Tasks;

namespace ModeSync.Tests.Unit.Tasks;

public class RecurrenceTests
{
    private static Recurrence Of(ScheduleType type, int interval = 1, string[]? days = null, int? monthDay = null, string? nth = null, string? rrule = null, DateOnly? until = null)
    {
        var r = Recurrence.From(type, interval, days, monthDay, nth, rrule, until, out var error);
        Assert.True(r is not null, error);
        return r;
    }

    private static DateOnly D(string iso) => DateOnly.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    private static string[] Next(Recurrence r, string start, string after, int count = 4) =>
        [.. r.NextDates(D(start), D(after), count).Select(d => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))];

    [Fact]
    public void Daily_every_n_days_counts_from_start()
    {
        Assert.Equal(["2026-12-02", "2026-12-03", "2026-12-04"], Next(Of(ScheduleType.Daily), "2026-12-01", "2026-12-01", 3));
        Assert.Equal(["2026-12-04", "2026-12-07", "2026-12-10"], Next(Of(ScheduleType.Daily, 3), "2026-12-01", "2026-12-02", 3));
        Assert.Equal("FREQ=DAILY;INTERVAL=3", Of(ScheduleType.Daily, 3).ToRRule());
    }

    [Fact]
    public void Weekdays_and_every_n_weeks()
    {
        // 2026-12-14 — понеділок.
        Assert.Equal(["2026-12-14", "2026-12-16", "2026-12-18", "2026-12-21"], Next(Of(ScheduleType.Weekdays, days: ["MO", "WE", "FR"]), "2026-12-14", "2026-12-13"));
        Assert.Equal(["2026-12-20", "2027-01-03", "2027-01-17"], Next(Of(ScheduleType.Weekly, 2, ["SU"]), "2026-12-14", "2026-12-14", 3));
        Assert.Equal(["2026-12-26", "2027-01-02"], Next(Of(ScheduleType.Weekly), "2026-12-19", "2026-12-19", 2));
        Assert.Equal("FREQ=WEEKLY;BYDAY=MO,WE,FR", Of(ScheduleType.Weekdays, days: ["FR", "MO", "WE"]).ToRRule());
    }

    [Fact]
    public void Monthly_by_day_last_day_and_nth_weekday()
    {
        Assert.Equal(["2027-01-01", "2027-02-01"], Next(Of(ScheduleType.Monthly, monthDay: 1), "2026-12-01", "2026-12-01", 2));
        Assert.Equal(["2027-03-15", "2027-06-15"], Next(Of(ScheduleType.Monthly, 3), "2026-12-15", "2026-12-15", 2));
        Assert.Equal(["2027-01-31", "2027-02-28", "2027-03-31"], Next(Of(ScheduleType.Monthly, monthDay: -1), "2026-12-31", "2026-12-31", 3));
        Assert.Equal(["2027-02-28", "2027-03-31"], Next(Of(ScheduleType.Monthly), "2027-01-31", "2027-01-31", 2));
        Assert.Equal(["2026-12-25", "2027-01-29", "2027-02-26"], Next(Of(ScheduleType.Monthly, nth: "-1FR"), "2026-12-01", "2026-12-01", 3));
        Assert.Equal(["2027-01-11"], Next(Of(ScheduleType.Monthly, nth: "2MO"), "2026-12-01", "2026-12-31", 1));
        Assert.Equal("FREQ=MONTHLY;BYDAY=-1FR", Of(ScheduleType.Monthly, nth: "-1FR").ToRRule());
    }

    [Fact]
    public void Yearly_keeps_the_date_and_handles_february_29()
    {
        Assert.Equal(["2027-05-13", "2028-05-13"], Next(Of(ScheduleType.Yearly), "2026-05-13", "2026-05-13", 2));
        Assert.Equal(["2029-02-28", "2032-02-29"], Next(Of(ScheduleType.Yearly), "2028-02-29", "2028-02-29", 1).Concat(Next(Of(ScheduleType.Yearly, 4), "2028-02-29", "2028-02-29", 1)));
    }

    [Fact]
    public void Custom_rrule_and_until()
    {
        var custom = Of(ScheduleType.Custom, rrule: "RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=TU,TH;UNTIL=20261231");
        Assert.Equal(["2026-12-15", "2026-12-17", "2026-12-29", "2026-12-31"], Next(custom, "2026-12-14", "2026-12-14", 10));
        Assert.Null(Recurrence.Parse("FREQ=HOURLY", out _));
        Assert.Null(Recurrence.Parse("FREQ=DAILY;BYSETPOS=1", out _));
        Assert.Null(Recurrence.From(ScheduleType.Weekdays, 1, [], null, null, null, null, out var error));
        Assert.Equal("schedule_weekdays:required", error);
    }

    [Fact]
    public void Local_time_survives_daylight_saving_switch()
    {
        var kyiv = LocalTime.Zone("Europe/Kyiv");
        var daily = Of(ScheduleType.Daily);

        // У 2027 році літній час у Києві починається 28 березня о 03:00.
        var before = LocalTime.ToUtc(D("2027-03-27"), new TimeOnly(9, 0), kyiv);
        var after = LocalTime.ToUtc(daily.Next(D("2027-03-01"), D("2027-03-27"))!.Value, new TimeOnly(9, 0), kyiv);

        Assert.Equal(new DateTimeOffset(2027, 3, 27, 7, 0, 0, TimeSpan.Zero), before);
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 6, 0, 0, TimeSpan.Zero), after);
        Assert.Equal(new TimeOnly(9, 0), LocalTime.TimeOf(after, kyiv));

        // 03:30 того дня не існує — переносимо на 04:30 літнього часу.
        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 30, 0, TimeSpan.Zero), LocalTime.ToUtc(D("2027-03-28"), new TimeOnly(3, 30), kyiv));
    }
}
