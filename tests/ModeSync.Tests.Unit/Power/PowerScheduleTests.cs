using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Tests.Unit.Power;

public sealed class PowerScheduleTests
{
    private static readonly Guid Source = Guid.CreateVersion7();

    [Fact]
    public void Republishing_the_same_schedule_keeps_the_hash()
    {
        var first = Day(Hours((10, 1), (11, 1)), "2026-12-16T06:00:00Z");
        var again = Day(Hours((10, 1), (11, 1)), "2026-12-16T08:00:00Z");

        Assert.Equal(first.ContentHash, again.ContentHash);
    }

    [Fact]
    public void Changing_one_interval_gives_a_diff()
    {
        var before = Day(Hours((10, 1), (11, 1), (18, 2)));
        var after = Day(Hours((10, 1), (11, 1), (18, 1)));

        Assert.NotEqual(before.ContentHash, after.ContentHash);
        var (added, removed) = PowerSchedule.Diff(before.Intervals, after.Intervals);
        Assert.Equal([new OutageInterval(1110, 1140, OutageKind.Definite)], added);
        Assert.Empty(removed);
    }

    [Fact]
    public void Hourly_halves_merge_into_intervals()
    {
        Assert.Equal(
            [new OutageInterval(390, 480, OutageKind.Definite), new OutageInterval(720, 750, OutageKind.Definite)],
            PowerSchedule.FromHourly(Hours((6, 3), (7, 1), (12, 2))));
    }

    [Theory]
    [InlineData(599, PowerState.On)]
    [InlineData(600, PowerState.Off)]
    [InlineData(719, PowerState.Off)]
    [InlineData(720, PowerState.On)]
    public void Power_state_switches_on_interval_borders(int minute, PowerState expected) =>
        Assert.Equal(expected, PowerSchedule.StateAt(Day(Hours((10, 1), (11, 1))), minute));

    [Fact]
    public void Unknown_half_hours_and_emergency_give_unknown_state()
    {
        var waiting = PowerScheduleSync.Normalize(Row([], "WaitingForSchedule"), Source, DateTimeOffset.UtcNow).First();
        var emergency = Day(Hours((10, 1)), status: PowerSchedule.EmergencyShutdowns);

        Assert.Equal(PowerState.Unknown, PowerSchedule.StateAt(waiting, 300));
        Assert.Equal(PowerState.Unknown, PowerSchedule.StateAt(emergency, 300));
        Assert.Equal(PowerState.Unknown, PowerSchedule.StateAt(null, 300));
    }

    [Fact]
    public void Exact_operator_intervals_win_over_hourly_rounding()
    {
        var row = Row(Hours((10, 1))) with { TodayIntervals = [new AeInterval(610, 655, "shutdown"), new AeInterval(700, 720, "possible")] };
        var day = PowerScheduleSync.Normalize(row, Source, DateTimeOffset.UtcNow).First();

        Assert.Equal([new OutageInterval(610, 655, OutageKind.Definite), new OutageInterval(700, 720, OutageKind.Possible)], day.Intervals);
        Assert.Equal(PowerState.On, PowerSchedule.StateAt(day, 705));
    }

    [Theory]
    [InlineData(PowerRequestKind.Check, 200)]
    [InlineData(PowerRequestKind.Sync, 200)]
    [InlineData(PowerRequestKind.Setup, 250)]
    public void Planner_keeps_setup_reserve(PowerRequestKind kind, int allowance) =>
        Assert.Equal(allowance, PowerBudgetPlanner.Allowance(kind, 250, 50));

    [Fact]
    public void Server_remaining_quota_also_protects_the_reserve()
    {
        Assert.False(PowerBudgetPlanner.Allows(PowerRequestKind.Check, 50, 50));
        Assert.True(PowerBudgetPlanner.Allows(PowerRequestKind.Setup, 1, 50));
        Assert.False(PowerBudgetPlanner.Allows(PowerRequestKind.Setup, 0, 50));
        Assert.True(PowerBudgetPlanner.Allows(PowerRequestKind.Check, null, 50));
        Assert.True(PowerBudgetPlanner.SkipCheck(30, 250, new TimeOnly(12, 0)));
        Assert.False(PowerBudgetPlanner.SkipCheck(30, 250, new TimeOnly(19, 0)));
    }

    private static PowerScheduleDay Day(int[] hours, string? updated = null, string status = "ScheduleApplies") =>
        PowerScheduleSync.Normalize(Row(hours, status) with { Updated = updated }, Source, DateTimeOffset.UtcNow).First();

    private static AeShutdownRow Row(int[] hours, string status = "ScheduleApplies") =>
        new("op", "1.1", null, hours, [], "2026-12-16", "2026-12-17", status, "WaitingForSchedule", null, null, null, null);

    private static int[] Hours(params (int Hour, int Value)[] values)
    {
        var hours = new int[24];
        foreach (var (hour, value) in values)
        {
            hours[hour] = value;
        }

        return hours;
    }
}
