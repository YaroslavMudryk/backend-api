using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Calendar;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Reminders;

/// <summary>
/// Надсилає нагадування, час яких настав. Кожне спочатку «забирається» умовним оновленням за версією в транзакції разом
/// зі створенням сповіщення, тож навіть два вузли одночасно не надішлють одне нагадування двічі.
/// </summary>
public static class ReminderDispatcher
{
    /// <summary>Пізніше за це (простій сервера) нагадування вже не надсилається, а позначається пропущеним.</summary>
    public static readonly TimeSpan MaxLateness = TimeSpan.FromHours(1);

    public static async Task<int> DispatchAsync(ModeSyncDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.Reminders.AsNoTracking()
            .Where(r => (r.Status == ReminderStatus.Pending || r.Status == ReminderStatus.Snoozed) && r.RemindAt <= now)
            .OrderBy(r => r.RemindAt).Take(500).ToListAsync(ct);
        var sent = 0;
        foreach (var r in due)
        {
            var user = await db.Users.AsNoTracking().Where(u => u.Id == r.UserId).Select(u => new { u.Timezone, u.Language, u.AllDayReminderTime }).SingleAsync(ct);
            var zone = LocalTime.Zone(user.Timezone);
            var (title, body, location) = await DescribeAsync(db, r, zone, user.Language, ct);
            var ev = r.TargetType == ReminderTarget.Event ? await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == r.TargetId, ct) : null;
            var next = ev is { RecurrenceRule: not null } && r.OffsetMinutes is { } offset ? ReminderSchedule.Next(ev, offset, r.RemindAt!.Value, zone, user.AllDayReminderTime) : null;
            var late = now - r.RemindAt > MaxLateness;
            var status = next is not null ? ReminderStatus.Pending : late ? ReminderStatus.Missed : ReminderStatus.Sent;

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var claimed = await db.Reminders.Where(x => x.Id == r.Id && x.Version == r.Version).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Version, r.Version + 1)
                .SetProperty(x => x.Status, status)
                .SetProperty(x => x.SentAt, late ? r.SentAt : now)
                .SetProperty(x => x.RemindAt, next.HasValue ? next.Value.RemindAt : r.RemindAt)
                .SetProperty(x => x.OccursAt, next.HasValue ? next.Value.Occurs : r.OccursAt)
                .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimed == 0 || late)
            {
                await tx.CommitAsync(ct);
                continue;
            }

            var typeKey = r.TargetType switch
            {
                ReminderTarget.Event => "event.reminder",
                ReminderTarget.Task => "task.reminder",
                ReminderTarget.Debt => "debt.due_soon",
                _ => "reminder.custom",
            };
            var draft = new NotificationDraft(
                typeKey, title, body, r.TargetType == ReminderTarget.None ? "reminder" : r.TargetType.ToString().ToLowerInvariant(), r.TargetId ?? r.Id,
                DedupKey: $"reminder:{r.Id}:{r.RemindAt:O}", ForceInQuietHours: r.AllowInQuietHours);
            await Notifier.PublishAsync(db, draft, [new(r.UserId, location)], now, ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            sent++;
        }

        return sent;
    }

    private static async Task<(string Title, string? Body, Guid? Location)> DescribeAsync(
        ModeSyncDbContext db, Reminder r, TimeZoneInfo zone, string language, CancellationToken ct)
    {
        string When(DateTimeOffset? at, bool allDay) => at is not { } a ? ""
            : TimeZoneInfo.ConvertTime(a, zone).ToString(allDay ? "dd.MM" : "dd.MM HH:mm", CultureInfo.InvariantCulture);
        switch (r.TargetType)
        {
            case ReminderTarget.Event when await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.Id == r.TargetId, ct) is { } e:
                return (e.Title, Messages.Text("notify.starts_at", language, When(r.OccursAt ?? e.StartsAt, e.AllDay)), e.LocationId);
            case ReminderTarget.Task when await db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking().SingleOrDefaultAsync(t => t.Id == r.TargetId, ct) is { } t:
                return (t.Title, Messages.Text("notify.due_at", language, When(t.DueAt, !t.DueHasTime)), t.LocationId);
            case ReminderTarget.Debt when await db.Debts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == r.TargetId, ct) is { } d:
                return (d.Description ?? $"{d.RemainingAmount.ToString("0.00", CultureInfo.InvariantCulture)} {d.Currency}", Messages.Text("notify.due_at", language, When(d.DueAt, false)), d.LocationId);
            case ReminderTarget.None when r.Condition?.Split('@') is [var kind, var id] && Guid.TryParse(id, out var locationId):
                var name = await db.Locations.AsNoTracking().Where(l => l.Id == locationId).Select(l => l.Name).SingleOrDefaultAsync(ct);
                return (r.Title ?? Messages.Text("notify.reminder", language), Messages.Text($"notify.condition.{kind}", language, name ?? ""), locationId);
            default:
                return (r.Title ?? Messages.Text("notify.reminder", language), null, null);
        }
    }
}
