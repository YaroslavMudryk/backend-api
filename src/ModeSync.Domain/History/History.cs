using ModeSync.Domain.Alerts;
using ModeSync.Domain.Power;

namespace ModeSync.Domain.History;

public enum PowerChangeSource
{
    Schedule,
    Manual,
}

/// <summary>Період стану світла локації: відкривається при зміні <c>Location.CurrentPowerState</c>, <see cref="EndedAt"/> = null — поточний.</summary>
public class PowerStateChange
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid LocationId { get; set; }

    public PowerState State { get; set; }

    public PowerChangeSource Source { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>Період тривоги регіону (червоний або жовтий рівень); зміна рівня закриває період і відкриває новий.</summary>
public class AirAlertPeriod
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public int RegionUid { get; set; }

    public AlertState Level { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }
}

public sealed record HistoryPeriod<T>(DateTimeOffset Start, DateTimeOffset? End, T Tag);

public sealed record HistoryDay(DateOnly Date, int Minutes, int Count);

public sealed record HistorySummary(int Count, int Minutes, double Share, int LongestMinutes, int AverageMinutes);

public sealed record HistoryStatsResult(HistorySummary Summary, List<HistoryDay> Days, int[] Hours);

/// <summary>Статистика за останні N днів (дні — у часовому поясі локації, поточний період рахується до «зараз»).</summary>
public static class HistoryStats
{
    /// <summary>Початок вікна: північ (локальна) N−1 днів тому.</summary>
    public static DateTimeOffset WindowStart(int days, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var midnight = today.AddDays(1 - days).ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
    }

    /// <summary>Склеює періоди, що йдуть впритул (зміна джерела чи рівня без перерви), у один; <paramref name="combine"/> — тег склеєного.</summary>
    public static List<HistoryPeriod<T>> Merge<T>(IEnumerable<HistoryPeriod<T>> periods, Func<T, T, T> combine)
    {
        var merged = new List<HistoryPeriod<T>>();
        foreach (var p in periods.OrderBy(p => p.Start))
        {
            if (merged.Count > 0 && merged[^1] is { End: { } end } last && p.Start <= end)
            {
                merged[^1] = new HistoryPeriod<T>(last.Start, p.End, combine(last.Tag, p.Tag));
            }
            else
            {
                merged.Add(p);
            }
        }

        return merged;
    }

    public static HistoryStatsResult Build<T>(IReadOnlyList<HistoryPeriod<T>> periods, int days, DateTimeOffset now, TimeZoneInfo zone)
    {
        var from = WindowStart(days, now, zone);
        var firstDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        var dayMinutes = new double[days];
        var dayCounts = new int[days];
        var hourMinutes = new double[24];
        var durations = new List<double>();
        foreach (var p in periods)
        {
            var start = p.Start < from ? from : p.Start;
            var end = p.End is { } e && e < now ? e : now;
            if (end <= start)
            {
                continue;
            }

            durations.Add((end - start).TotalMinutes);
            if (Day(start) is var startDay && startDay >= 0 && startDay < days)
            {
                dayCounts[startDay]++;
            }

            // Шматками до наступної години: пояс України зсувається на цілі години, тож межі годин UTC і локальні збігаються.
            for (var t = start; t < end;)
            {
                var next = new DateTimeOffset(t.UtcDateTime.Date.AddHours(t.UtcDateTime.Hour + 1), TimeSpan.Zero);
                var chunkEnd = next < end ? next : end;
                var minutes = (chunkEnd - t).TotalMinutes;
                hourMinutes[TimeZoneInfo.ConvertTime(t, zone).Hour] += minutes;
                if (Day(t) is var d && d >= 0 && d < days)
                {
                    dayMinutes[d] += minutes;
                }

                t = chunkEnd;
            }
        }

        var total = durations.Sum();
        var window = (now - from).TotalMinutes;
        var summary = new HistorySummary(
            durations.Count,
            (int)Math.Round(total),
            window > 0 ? Math.Round(total / window, 4) : 0,
            durations.Count > 0 ? (int)Math.Round(durations.Max()) : 0,
            durations.Count > 0 ? (int)Math.Round(total / durations.Count) : 0);
        var list = Enumerable.Range(0, days).Select(i => new HistoryDay(firstDay.AddDays(i), (int)Math.Round(dayMinutes[i]), dayCounts[i])).ToList();
        return new HistoryStatsResult(summary, list, [.. hourMinutes.Select(m => (int)Math.Round(m))]);

        int Day(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, zone).DateTime).DayNumber - firstDay.DayNumber;
    }
}
