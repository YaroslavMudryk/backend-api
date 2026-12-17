using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Calendar;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Reminders;

/// <summary>Нагадування за умовою: коли стан локації змінився, їм ставиться час «зараз», далі їх надсилає <see cref="ReminderDispatcher"/>.</summary>
public static class ConditionReminders
{
    public const string PowerOn = "power_state=ON";
    public const string PowerOff = "power_state=OFF";
    public const string AlertEnded = "alert=ENDED";

    public static readonly string[] Kinds = [PowerOn, PowerOff, AlertEnded];

    public static Task<int> TriggerAsync(ModeSyncDbContext db, string kind, Guid locationId, DateTimeOffset now, CancellationToken ct)
    {
        var condition = $"{kind}@{locationId}";
        return db.Reminders.Where(r => r.Condition == condition && r.Status == ReminderStatus.Pending && r.RemindAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RemindAt, now).SetProperty(r => r.OccursAt, now).SetProperty(r => r.UpdatedAt, now), ct);
    }
}
