using ModeSync.Domain.Calendar;
using ModeSync.Domain.Tasks;

namespace ModeSync.Tests.Unit.Calendar;

public sealed class ReminderScheduleTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static readonly TimeOnly NineAm = new(9, 0);

    private static DateTimeOffset Local(int y, int m, int d, int h, int min = 0) => LocalTime.ToUtc(new DateOnly(y, m, d), new TimeOnly(h, min), Kyiv);

    [Fact]
    public void Day_before_an_all_day_event_fires_at_the_all_day_reminder_time()
    {
        var birthday = Local(2027, 5, 10, 0);

        Assert.Equal(Local(2027, 5, 9, 9), ReminderSchedule.At(birthday, allDay: true, 1440, Kyiv, NineAm));
        Assert.Equal(Local(2027, 5, 10, 9), ReminderSchedule.At(birthday, allDay: true, 0, Kyiv, NineAm));
        Assert.Equal(Local(2027, 5, 10, 8), ReminderSchedule.At(birthday, allDay: true, 60, Kyiv, NineAm));
    }

    [Fact]
    public void Daylight_saving_switch_does_not_move_a_day_before_reminder()
    {
        // 28.03.2027 у Києві годинник переводять уперед: між 10:00 у суботу й 10:00 у неділю лише 23 години.
        var doctor = Local(2027, 3, 28, 10);
        var reminder = ReminderSchedule.At(doctor, allDay: false, 1440, Kyiv, NineAm);

        Assert.Equal(new TimeOnly(10, 0), LocalTime.TimeOf(reminder, Kyiv));
        Assert.Equal(TimeSpan.FromHours(23), doctor - reminder);
        Assert.Equal(TimeSpan.FromMinutes(15), doctor - ReminderSchedule.At(doctor, allDay: false, 15, Kyiv, NineAm));
    }

    [Fact]
    public void Recurring_event_reminds_about_the_next_occurrence_at_the_same_local_time()
    {
        var weekly = new CalendarEvent { Title = "Тренування", StartsAt = Local(2027, 3, 20, 19), RecurrenceRule = "FREQ=WEEKLY" };

        var first = ReminderSchedule.Next(weekly, 60, Local(2027, 3, 19, 12), Kyiv, NineAm)!.Value;
        var second = ReminderSchedule.Next(weekly, 60, first.RemindAt, Kyiv, NineAm)!.Value;

        Assert.Equal((Local(2027, 3, 20, 19), Local(2027, 3, 20, 18)), first);
        Assert.Equal((Local(2027, 3, 27, 19), Local(2027, 3, 27, 18)), second);
        Assert.Equal(Local(2027, 4, 3, 19), ReminderSchedule.Next(weekly, 60, second.RemindAt, Kyiv, NineAm)!.Value.Occurs);
    }

    [Fact]
    public void Occurrences_far_from_the_start_are_found_without_walking_every_week()
    {
        var weekly = new CalendarEvent { Title = "x", StartsAt = Local(2020, 1, 6, 9), RecurrenceRule = "FREQ=WEEKLY", EndsAt = Local(2020, 1, 6, 10) };

        var june = weekly.Occurrences(Local(2027, 6, 1, 0), Local(2027, 7, 1, 0), Kyiv).ToList();

        Assert.Equal(4, june.Count);
        Assert.All(june, o => Assert.Equal((DayOfWeek.Monday, new TimeOnly(9, 0)), (TimeZoneInfo.ConvertTime(o, Kyiv).DayOfWeek, LocalTime.TimeOf(o, Kyiv))));
    }
}
