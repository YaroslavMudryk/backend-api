using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Notifications;

/// <summary>Сповіщення світла: зник / з'явився і зміна графіка черги на сьогодні чи завтра.</summary>
public static class PowerNotifications
{
    /// <summary><c>power.state_changed</c> учасникам локації (переходи з невідомого стану не сповіщають).</summary>
    public static async Task StateAsync(ModeSyncDbContext db, Location location, PowerState previous, Guid? actor, DateTimeOffset now, CancellationToken ct)
    {
        if (previous == PowerState.Unknown || location.CurrentPowerState == PowerState.Unknown || previous == location.CurrentPowerState)
        {
            return;
        }

        var on = location.CurrentPowerState == PowerState.On;
        await Reminders.ConditionReminders.TriggerAsync(db, on ? Reminders.ConditionReminders.PowerOn : Reminders.ConditionReminders.PowerOff, location.Id, now, ct);
        var title = on ? "@notify.power_on" : "@notify.power_off";
        var draft = new NotificationDraft("power.state_changed", title, TargetType: "location", TargetId: location.Id, DedupKey: $"power.state:{location.Id}", Args: [location.Name]);
        await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, location.Id, ct), location.Id, actor, now, ct);
    }

    /// <summary><c>power.schedule_changed</c> для змін графіка за останні 15 хв на сьогодні й завтра; кожна зміна — раз.</summary>
    public static async Task<int> SchedulesAsync(ModeSyncDbContext db, DateOnly today, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddMinutes(-15);
        var changes = await db.PowerScheduleChanges.AsNoTracking().Where(c => c.CreatedAt > since && c.Date >= today && c.Date <= today.AddDays(1)).ToListAsync(ct);
        var sent = 0;
        foreach (var change in changes)
        {
            var locations = await db.Locations.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking()
                .Where(l => l.PowerSourceId == change.PowerSourceId && l.PowerGroup == change.PowerGroup && (l.PowerInitiator == null || l.PowerInitiator == change.Initiator))
                .ToListAsync(ct);
            foreach (var location in locations)
            {
                var title = change.Date == today ? "@notify.power_schedule_today" : "@notify.power_schedule_tomorrow";
                var draft = new NotificationDraft("power.schedule_changed", title, TargetType: "location", TargetId: location.Id,
                    DedupKey: $"power.schedule_changed:{change.Id}:{location.Id}", Once: true, Args: [location.Name]);
                sent += await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, location.Id, ct), location.Id, null, now, ct);
            }
        }

        return sent;
    }
}
