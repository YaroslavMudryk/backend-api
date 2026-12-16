using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ModeSync.Domain.Calendar;
using ModeSync.Domain.Money;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Reminders;

/// <summary>
/// Одне місце, де час нагадувань іде за об'єктом: нове нагадування, зміна часу події, терміну справи чи боргу, їх видалення.
/// Нова справа чи борг з терміном отримують типові нагадування автора. Масові <c>ExecuteUpdate</c> його оминають.
/// </summary>
public sealed class ReminderScheduleInterceptor(TimeProvider time) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ScheduleAsync((ModeSyncDbContext)eventData.Context!, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await ScheduleAsync((ModeSyncDbContext)eventData.Context!, cancellationToken);
        return result;
    }

    private async Task ScheduleAsync(ModeSyncDbContext db, CancellationToken ct)
    {
        var entries = db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        var targets = new Dictionary<Guid, EntityEntry>();
        foreach (var entry in entries)
        {
            var timing = entry.Entity switch
            {
                CalendarEvent => (string[])[nameof(CalendarEvent.StartsAt), nameof(CalendarEvent.AllDay), nameof(CalendarEvent.RecurrenceRule), nameof(CalendarEvent.DeletedAt)],
                TaskItem => [nameof(TaskItem.DueAt), nameof(TaskItem.DueHasTime), nameof(TaskItem.DeletedAt), nameof(TaskItem.Status)],
                Debt => [nameof(Debt.DueAt), nameof(Debt.Status), nameof(Debt.DeletedAt)],
                _ => null,
            };
            if (timing is not null && (entry.State != EntityState.Modified || timing.Any(p => entry.Property(p).IsModified)))
            {
                targets[(Guid)entry.Property("Id").CurrentValue!] = entry;
            }
        }

        var added = entries.Where(e => e.Entity is Reminder && (e.State == EntityState.Added
            || (e.State == EntityState.Modified && e.Property(nameof(Reminder.OffsetMinutes)).IsModified))).Select(e => (Reminder)e.Entity).ToList();
        if (targets.Count == 0 && added.Count == 0)
        {
            return;
        }

        var ids = targets.Keys.ToList();
        var reminders = ids.Count == 0 ? [] : await db.Reminders.Where(r => r.TargetId != null && ids.Contains(r.TargetId.Value)
            && r.Status != ReminderStatus.Dismissed && r.Status != ReminderStatus.Done).ToListAsync(ct);
        reminders.AddRange(added.Where(r => !reminders.Contains(r)));
        await AddDefaultsAsync(db, targets.Values.Where(e => e.State == EntityState.Added), reminders, ct);

        var userIds = reminders.Select(r => r.UserId).Distinct().ToList();
        var users = await db.Users.Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.Timezone, u.AllDayReminderTime }).ToDictionaryAsync(u => u.Id, ct);
        var now = time.GetUtcNow();
        foreach (var reminder in reminders)
        {
            if (reminder.OffsetMinutes is not { } offset || reminder.TargetId is not { } targetId || !users.TryGetValue(reminder.UserId, out var user))
            {
                // Абсолютне нагадування: час задано явно.
                reminder.OccursAt ??= reminder.RemindAt;
                continue;
            }

            var target = targets.TryGetValue(targetId, out var e) ? (e.State == EntityState.Deleted ? null : e.Entity) : await FindAsync(db, reminder, ct);
            var zone = Domain.Tasks.LocalTime.Zone(user.Timezone);
            var next = target switch
            {
                CalendarEvent { DeletedAt: null } ev => ReminderSchedule.Next(ev, offset, now, zone, user.AllDayReminderTime),
                TaskItem { DeletedAt: null, DueAt: { } due, Status: not TaskState.Done } t => One(due, !t.DueHasTime, offset, zone, user.AllDayReminderTime),
                Debt { DeletedAt: null, DueAt: { } due, Status: DebtStatus.Open or DebtStatus.PartiallyPaid } => One(due, false, offset, zone, user.AllDayReminderTime),
                _ => null,
            };
            if (next is { } n)
            {
                (reminder.OccursAt, reminder.RemindAt) = n;
                reminder.Status = n.RemindAt > now ? ReminderStatus.Pending : reminder.Status == ReminderStatus.Pending ? ReminderStatus.Missed : reminder.Status;
            }
            else if (reminder.Status is ReminderStatus.Pending or ReminderStatus.Snoozed)
            {
                // Об'єкт видалено, виконано або без терміну — нагадувати нема про що.
                reminder.Status = ReminderStatus.Dismissed;
            }
        }
    }

    private static (DateTimeOffset Occurs, DateTimeOffset RemindAt)? One(DateTimeOffset due, bool allDay, int offset, TimeZoneInfo zone, TimeOnly allDayTime) =>
        (due, ReminderSchedule.At(due, allDay, offset, zone, allDayTime));

    private static async Task<object?> FindAsync(ModeSyncDbContext db, Reminder r, CancellationToken ct) => r.TargetType switch
    {
        ReminderTarget.Event => await db.Events.FindAsync([r.TargetId], ct),
        ReminderTarget.Task => await db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).FirstOrDefaultAsync(t => t.Id == r.TargetId, ct),
        ReminderTarget.Debt => await db.Debts.FindAsync([r.TargetId], ct),
        _ => null,
    };

    /// <summary>Нова справа чи борг з терміном — типові нагадування автора.</summary>
    private static async Task AddDefaultsAsync(ModeSyncDbContext db, IEnumerable<EntityEntry> created, List<Reminder> reminders, CancellationToken ct)
    {
        foreach (var entry in created)
        {
            var (type, id, owner) = entry.Entity switch
            {
                TaskItem { DueAt: not null } t => (ReminderTarget.Task, t.Id, t.CreatedBy),
                Debt { DueAt: not null } d => (ReminderTarget.Debt, d.Id, d.UserId),
                _ => (ReminderTarget.None, Guid.Empty, Guid.Empty),
            };
            if (type == ReminderTarget.None || reminders.Any(r => r.TargetId == id))
            {
                continue;
            }

            var defaults = await db.Users.Where(u => u.Id == owner)
                .Select(u => type == ReminderTarget.Task ? u.DefaultTaskReminders : u.DefaultDebtReminders).SingleOrDefaultAsync(ct) ?? [];
            foreach (var minutes in defaults.Distinct())
            {
                var reminder = new Reminder
                {
                    UserId = owner, TargetType = type, TargetId = id, OffsetMinutes = minutes, OffsetPreset = Reminder.PresetOf(minutes), Channels = ["PUSH", "IN_APP"],
                };
                db.Reminders.Add(reminder);
                reminders.Add(reminder);
            }
        }
    }
}
