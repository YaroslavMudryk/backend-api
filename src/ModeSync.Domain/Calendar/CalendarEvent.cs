using ModeSync.Domain.Tasks;

namespace ModeSync.Domain.Calendar;

/// <summary>Подія календаря: разова або повторювана (RRULE), особиста або видима учасникам локації.</summary>
public class CalendarEvent : Entity
{
    public const int TitleMaxLength = 200;

    public Guid UserId { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    /// <summary>Заплановане приготування рецепта.</summary>
    public Guid? RecipeId { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    public DateTimeOffset? EndsAt { get; set; }

    public bool AllDay { get; set; }

    public string? RecurrenceRule { get; set; }

    public Guid? LocationId { get; set; }

    public string? Category { get; set; }

    public string? Color { get; set; }

    /// <summary>Локальні дати повторень, вилучених із серії (видалені або змінені окремо «лише ця подія»).</summary>
    public List<DateOnly> ExceptionDates { get; set; } = [];

    /// <summary>
    /// Початки повторень у межах [<paramref name="from"/>, <paramref name="to"/>): локальна дата за розкладом і той самий
    /// локальний час, що в першої події, тож перехід на літній час не зсуває подію.
    /// </summary>
    public IEnumerable<DateTimeOffset> Occurrences(DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone, int max = 500)
    {
        var rule = RecurrenceRule is null ? null : Recurrence.Parse(RecurrenceRule, out _);
        if (rule is null)
        {
            if (StartsAt < to && (EndsAt ?? StartsAt) >= from)
            {
                yield return StartsAt;
            }

            yield break;
        }

        var start = LocalTime.DateOf(StartsAt, zone);
        var time = LocalTime.TimeOf(StartsAt, zone);
        var duration = (EndsAt ?? StartsAt) - StartsAt;
        // Далеке минуле пропускаємо одразу до вікна (з запасом на тривалість і різницю часових поясів).
        var skipTo = LocalTime.DateOf(from, zone).AddDays(-2 - (int)duration.TotalDays);
        DateOnly? date = start < skipTo ? rule.Next(start, skipTo) : start;
        for (var i = 0; i < max && date is { } d; i++, date = rule.Next(start, d))
        {
            if (ExceptionDates.Contains(d))
            {
                continue;
            }

            var at = LocalTime.ToUtc(d, time, zone);
            if (at >= to)
            {
                yield break;
            }

            if (at + duration >= from)
            {
                yield return at;
            }
        }
    }
}

public enum ReminderTarget
{
    None,
    Event,
    Task,
    Debt,
}

public enum ReminderPreset
{
    AtTime,
    Min15,
    Hour1,
    Hour12,
    Day1,
    Week1,
    Custom,
}

public enum ReminderTrigger
{
    Time,
    Condition,
}

public enum ReminderStatus
{
    Pending,
    Sent,
    Snoozed,
    Dismissed,
    Done,

    /// <summary>Час минув, поки нагадування не могло бути надіслане (змінили час події, простій сервера).</summary>
    Missed,
}

/// <summary>
/// Нагадування користувача про подію, справу, борг або самостійне. Відносне (<see cref="OffsetMinutes"/>) перераховується
/// при зміні часу об'єкта; <see cref="RemindAt"/> — завжди UTC.
/// </summary>
public class Reminder : Entity
{
    public const int TitleMaxLength = 200;

    public Guid UserId { get; set; }

    public ReminderTarget TargetType { get; set; }

    public Guid? TargetId { get; set; }

    public string? Title { get; set; }

    public DateTimeOffset? RemindAt { get; set; }

    public int? OffsetMinutes { get; set; }

    public ReminderPreset? OffsetPreset { get; set; }

    /// <summary>Початок повторення, про яке нагадує (для повторюваних подій — найближче).</summary>
    public DateTimeOffset? OccursAt { get; set; }

    public List<string> Channels { get; set; } = [];

    public ReminderStatus Status { get; set; }

    public DateTimeOffset? SnoozedUntil { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Пробиває тихі години («навіть у тихі години»).</summary>
    public bool AllowInQuietHours { get; set; }

    public ReminderTrigger TriggerType { get; set; }

    /// <summary>
    /// Для <see cref="ReminderTrigger.Condition"/>: <c>power_state=ON@{location}</c>, <c>power_state=OFF@{location}</c> або
    /// <c>alert=ENDED@{location}</c>. Коли умова стає істинною, <see cref="RemindAt"/> ставиться на «зараз» і нагадування
    /// надсилається звичайним шляхом — один раз.
    /// </summary>
    public string? Condition { get; set; }

    public static int Minutes(ReminderPreset preset, int? custom) => preset switch
    {
        ReminderPreset.AtTime => 0,
        ReminderPreset.Min15 => 15,
        ReminderPreset.Hour1 => 60,
        ReminderPreset.Hour12 => 720,
        ReminderPreset.Day1 => 1440,
        ReminderPreset.Week1 => 10080,
        _ => custom ?? 0,
    };

    public static ReminderPreset PresetOf(int minutes) => minutes switch
    {
        0 => ReminderPreset.AtTime,
        15 => ReminderPreset.Min15,
        60 => ReminderPreset.Hour1,
        720 => ReminderPreset.Hour12,
        1440 => ReminderPreset.Day1,
        10080 => ReminderPreset.Week1,
        _ => ReminderPreset.Custom,
    };
}

public static class ReminderSchedule
{
    /// <summary>
    /// Час нагадування: цілі дні віднімаються в календарі користувача (за 1 день до 10:00 — о 10:00 напередодні навіть
    /// через перехід на літній час), решта хвилин — від реального моменту. Для події на весь день відлік іде від
    /// <paramref name="allDayTime"/> дня події.
    /// </summary>
    public static DateTimeOffset At(DateTimeOffset occurs, bool allDay, int offsetMinutes, TimeZoneInfo zone, TimeOnly allDayTime)
    {
        var date = LocalTime.DateOf(occurs, zone);
        var time = allDay ? allDayTime : LocalTime.TimeOf(occurs, zone);
        var days = offsetMinutes / 1440;
        return LocalTime.ToUtc(date.AddDays(-days), time, zone).AddMinutes(-(offsetMinutes % 1440));
    }

    /// <summary>Найближче повторення, нагадування про яке ще попереду; <c>null</c> — повторень більше немає.</summary>
    public static (DateTimeOffset Occurs, DateTimeOffset RemindAt)? Next(CalendarEvent e, int offsetMinutes, DateTimeOffset after, TimeZoneInfo zone, TimeOnly allDayTime)
    {
        var from = after.AddMinutes(offsetMinutes).AddDays(-1);
        foreach (var occurs in e.Occurrences(from, after.AddYears(2).AddMinutes(offsetMinutes), zone, max: 1000))
        {
            var at = At(occurs, e.AllDay, offsetMinutes, zone, allDayTime);
            if (at > after)
            {
                return (occurs, at);
            }
        }

        return null;
    }
}
