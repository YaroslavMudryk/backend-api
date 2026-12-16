using System.Globalization;

namespace ModeSync.Domain.Tasks;

public enum ScheduleType
{
    Daily,
    Weekdays,
    Weekly,
    Monthly,
    Yearly,
    Custom,
}

public enum ScheduleAnchor
{
    /// <summary>Наступна дата за календарем (завжди щосуботи).</summary>
    Calendar,

    /// <summary>Наступна дата від дня виконання (через 3 дні після того, як зробили).</summary>
    Completion,
}

/// <summary>
/// Розклад повторення в локальних датах локації. Усі типи зводяться до чотирьох частот RRULE
/// (<c>DAILY</c>, <c>WEEKLY</c>, <c>MONTHLY</c>, <c>YEARLY</c>); <see cref="ScheduleType.Custom"/> — той самий набір,
/// заданий рядком RRULE. Тиждень починається з понеділка.
/// </summary>
/// <param name="MonthWeekday">Для <c>MONTHLY</c> за днем тижня: (-1, П'ятниця) — остання п'ятниця.</param>
public sealed record Recurrence(
    string Freq,
    int Interval = 1,
    IReadOnlyList<DayOfWeek>? Weekdays = null,
    int? MonthDay = null,
    (int Ordinal, DayOfWeek Day)? MonthWeekday = null,
    DateOnly? Until = null)
{
    private static readonly string[] DayCodes = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];

    /// <summary>Розклад з полів справи; <c>null</c> — недійсні поля (помилка в <paramref name="error"/>).</summary>
    public static Recurrence? From(
        ScheduleType type, int interval, IReadOnlyList<string>? weekdays, int? monthDay, string? monthWeekday, string? rrule, DateOnly? until, out string? error)
    {
        error = null;
        if (type == ScheduleType.Custom)
        {
            return Parse(rrule, out error);
        }

        if (interval is < 1 or > 365)
        {
            error = "schedule_interval:range:1..365";
            return null;
        }

        var days = new List<DayOfWeek>();
        foreach (var code in weekdays ?? [])
        {
            if (Day(code) is not { } day)
            {
                error = "schedule_weekdays:unknown_day";
                return null;
            }

            days.Add(day);
        }

        (int, DayOfWeek)? nth = null;
        if (monthWeekday is not null && (nth = NthDay(monthWeekday)) is null)
        {
            error = "schedule_month_weekday:format";
            return null;
        }

        if (monthDay is not null and not (-1 or (>= 1 and <= 31)))
        {
            error = "schedule_month_day:range";
            return null;
        }

        if (type == ScheduleType.Weekdays && days.Count == 0)
        {
            error = "schedule_weekdays:required";
            return null;
        }

        return type switch
        {
            ScheduleType.Daily => new Recurrence("DAILY", interval, Until: until),
            ScheduleType.Weekdays or ScheduleType.Weekly => new Recurrence("WEEKLY", type == ScheduleType.Weekdays ? 1 : interval, days.Count > 0 ? days : null, Until: until),
            ScheduleType.Monthly => new Recurrence("MONTHLY", interval, MonthDay: monthDay, MonthWeekday: nth, Until: until),
            _ => new Recurrence("YEARLY", interval, Until: until),
        };
    }

    /// <summary>Підтримуваний набір RRULE: <c>FREQ</c>, <c>INTERVAL</c>, <c>BYDAY</c>, <c>BYMONTHDAY</c>, <c>UNTIL</c>.</summary>
    public static Recurrence? Parse(string? rrule, out string? error)
    {
        error = "recurrence_rule:unsupported";
        string? freq = null;
        var interval = 1;
        List<DayOfWeek>? days = null;
        (int, DayOfWeek)? nth = null;
        int? monthDay = null;
        DateOnly? until = null;
        foreach (var part in (rrule ?? "").Trim().Replace("RRULE:", "", StringComparison.OrdinalIgnoreCase).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2)
            {
                return null;
            }

            var value = kv[1].ToUpperInvariant();
            switch (kv[0].ToUpperInvariant())
            {
                case "FREQ" when value is "DAILY" or "WEEKLY" or "MONTHLY" or "YEARLY":
                    freq = value;
                    break;
                case "INTERVAL" when int.TryParse(value, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 365:
                    interval = n;
                    break;
                case "BYMONTHDAY" when int.TryParse(value, CultureInfo.InvariantCulture, out var d) && d is -1 or (>= 1 and <= 31):
                    monthDay = d;
                    break;
                case "UNTIL" when DateOnly.TryParseExact(value[..Math.Min(8, value.Length)], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var u):
                    until = u;
                    break;
                case "BYDAY":
                    foreach (var code in value.Split(','))
                    {
                        if (Day(code) is { } day)
                        {
                            (days ??= []).Add(day);
                        }
                        else if (NthDay(code) is { } n2 && nth is null)
                        {
                            nth = n2;
                        }
                        else
                        {
                            return null;
                        }
                    }

                    break;
                default:
                    return null;
            }
        }

        if (freq is null || (nth is not null && (freq != "MONTHLY" || days is not null)) || (days is not null && freq != "WEEKLY"))
        {
            return null;
        }

        error = null;
        return new Recurrence(freq, interval, days, monthDay, nth, until);
    }

    public string ToRRule()
    {
        var parts = new List<string> { $"FREQ={Freq}" };
        if (Interval != 1)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"INTERVAL={Interval}"));
        }

        if (Weekdays is { Count: > 0 })
        {
            parts.Add("BYDAY=" + string.Join(',', Weekdays.Distinct().OrderBy(d => ((int)d + 6) % 7).Select(d => DayCodes[(int)d])));
        }

        if (MonthWeekday is var (ordinal, day))
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"BYDAY={ordinal}{DayCodes[(int)day]}"));
        }

        if (MonthDay is { } md)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"BYMONTHDAY={md}"));
        }

        if (Until is { } until)
        {
            parts.Add("UNTIL=" + until.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        }

        return string.Join(';', parts);
    }

    /// <summary>
    /// Перша дата розкладу після <paramref name="after"/>. <paramref name="start"/> — опорна дата: від неї рахуються
    /// «кожні N» і за нею беруться день тижня / число, якщо їх не задано. <c>null</c> — розклад закінчився.
    /// </summary>
    public DateOnly? Next(DateOnly start, DateOnly after)
    {
        // ponytail: перебір днів; для інтервалів до 365 років це до ~10^5 кроків, у межах мілісекунд.
        var from = after < start ? start : after.AddDays(1);
        var limit = from.AddYears(Freq == "YEARLY" ? Interval * 8 + 8 : 8);
        for (var d = from; d <= limit && (Until is null || d <= Until); d = d.AddDays(1))
        {
            if (Matches(start, d))
            {
                return d;
            }
        }

        return null;
    }

    public IReadOnlyList<DateOnly> NextDates(DateOnly start, DateOnly after, int count)
    {
        var dates = new List<DateOnly>();
        while (dates.Count < count && Next(start, after) is { } next)
        {
            dates.Add(next);
            after = next;
        }

        return dates;
    }

    private bool Matches(DateOnly start, DateOnly d)
    {
        var months = ((d.Year - start.Year) * 12) + d.Month - start.Month;
        var lastDay = DateTime.DaysInMonth(d.Year, d.Month);
        switch (Freq)
        {
            case "DAILY":
                return (d.DayNumber - start.DayNumber) % Interval == 0;
            case "WEEKLY":
                var weeks = (Monday(d).DayNumber - Monday(start).DayNumber) / 7;
                return weeks % Interval == 0 && (Weekdays is { Count: > 0 } ? Weekdays.Contains(d.DayOfWeek) : d.DayOfWeek == start.DayOfWeek);
            case "MONTHLY":
                if (months % Interval != 0)
                {
                    return false;
                }

                if (MonthWeekday is var (ordinal, day))
                {
                    var index = ordinal > 0 ? ((d.Day - 1) / 7) + 1 : -(((lastDay - d.Day) / 7) + 1);
                    return d.DayOfWeek == day && index == ordinal;
                }

                var target = MonthDay ?? start.Day;
                return d.Day == (target == -1 ? lastDay : Math.Min(target, lastDay));
            default:
                return (d.Year - start.Year) % Interval == 0 && d.Month == start.Month && d.Day == Math.Min(start.Day, lastDay);
        }
    }

    private static DateOnly Monday(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private static DayOfWeek? Day(string code) => Array.IndexOf(DayCodes, code.Trim().ToUpperInvariant()) is var i and >= 0 ? (DayOfWeek)i : null;

    private static (int, DayOfWeek)? NthDay(string code)
    {
        code = code.Trim().ToUpperInvariant();
        return code.Length >= 3 && int.TryParse(code[..^2], CultureInfo.InvariantCulture, out var n) && n is (>= -5 and <= -1) or (>= 1 and <= 5) && Day(code[^2..]) is { } day
            ? (n, day)
            : null;
    }
}

public static class LocalTime
{
    /// <summary>Локальний час у часовому поясі → UTC. Неіснуючий час (перехід на літній) зсувається вперед на годину.</summary>
    public static DateTimeOffset ToUtc(DateOnly date, TimeOnly time, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    public static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    public static DateOnly DateOf(DateTimeOffset instant, TimeZoneInfo zone) => Today(instant, zone);

    public static TimeOnly TimeOf(DateTimeOffset instant, TimeZoneInfo zone) => TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

    public static TimeZoneInfo Zone(string id) => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : TimeZoneInfo.Utc;
}
