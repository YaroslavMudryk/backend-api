using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Power;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Jobs;

/// <summary>
/// Кожні 5 хв: «світло вимкнуть о 14:00» учасникам локацій, де за графіком відключення настане через стільки хвилин,
/// скільки людина задала порогом (за замовчуванням 30). Одне сповіщення на відключення.
/// </summary>
/// <remarks>ponytail: вікно 5 хв збігається з розкладом; пропущений запуск (простій) не наздоганяємо.</remarks>
public sealed class PowerOffSoonJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var now = time.GetUtcNow();
        var locations = await db.Locations.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking()
            .Where(l => l.PowerSourceId != null && l.PowerGroup != null).ToListAsync(ct);
        var sources = locations.Select(l => l.PowerSourceId!.Value).Distinct().ToList();
        var from = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        var days = await db.PowerScheduleDays.AsNoTracking().Where(d => sources.Contains(d.PowerSourceId) && d.Date >= from && d.Date <= from.AddDays(3)).ToListAsync(ct);
        var sent = 0;
        foreach (var l in locations)
        {
            var zone = LocalTime.Zone(l.TimeZone);
            var today = LocalTime.Today(now, zone);
            var local = TimeZoneInfo.ConvertTime(now, zone);
            var next = PowerSchedule.NextChange(
                PowerScheduleSync.DayFor(l, days.Where(d => d.Date == today)), PowerScheduleSync.DayFor(l, days.Where(d => d.Date == today.AddDays(1))),
                l.CurrentPowerState, (local.Hour * 60) + local.Minute);
            if (next is not (var minute, PowerState.Off))
            {
                continue;
            }

            var at = LocalTime.ToUtc(today.AddDays(minute / 1440), TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute % 1440)), zone);
            var left = (decimal)(at - now).TotalMinutes;
            var members = await db.LocationMembers.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter])
                .Where(m => m.LocationId == l.Id).Select(m => m.UserId).ToListAsync(ct);
            var prefs = (await db.NotificationPreferences.AsNoTracking()
                .Where(p => members.Contains(p.UserId) && p.TypeKey == NotificationThresholds.PowerOffSoon).ToListAsync(ct)).ToLookup(p => p.UserId);
            var due = members.Where(u => NotificationThresholds.For(prefs[u], NotificationThresholds.PowerOffSoon, l.Id) is var t
                && left <= t && left > t - (decimal)Window.TotalMinutes).Select(u => new Recipient(u, l.Id)).ToList();
            if (due.Count == 0)
            {
                continue;
            }

            var clock = TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
            sent += (await Notifier.PublishAsync(
                db, new NotificationDraft(NotificationThresholds.PowerOffSoon, "@notify.power_off_soon", DedupKey: $"power.off_soon:{l.Id}:{at:yyyyMMddHHmm}",
                    ListLocations: true, Args: [clock]), due, now, ct)).Count;
        }

        run.Summary = $"{sent} notifications";
    }
}

/// <summary>
/// Після оновлення курсів: валюта з обраних змінилась за добу більше за поріг людини (за замовчуванням 1 %) —
/// сповіщення раз на день на валюту. Джерело й сторона курсу — з налаштувань людини.
/// </summary>
public static class FxChangeNotifier
{
    public static async Task<int> NotifyAsync(ModeSyncDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var type = await db.NotificationTypes.AsNoTracking().SingleAsync(t => t.Key == NotificationThresholds.FxChanged, ct);
        if (type.Policy == NotificationPolicy.Disabled)
        {
            return 0;
        }

        var today = LocalTime.Today(now, LocalTime.Zone("Europe/Kyiv"));
        var rates = await db.ExchangeRates.AsNoTracking().Where(r => r.RateDate >= today.AddDays(-7) && r.RateDate <= today).ToListAsync(ct);
        var users = await db.Users.AsNoTracking().Where(u => u.Status == ModeSync.Domain.Users.UserStatus.Active)
            .Select(u => new { u.Id, u.FxSource, u.FxRateSide, u.FavoriteCurrencies }).ToListAsync(ct);
        var prefs = (await db.NotificationPreferences.AsNoTracking().Where(p => p.LocationId == null && (p.TypeKey == type.Key || p.Group == type.Group)).ToListAsync(ct))
            .ToLookup(p => p.UserId);
        var already = (await db.Notifications.AsNoTracking().Where(n => n.TypeKey == type.Key && n.GroupKey!.StartsWith($"fx.changed:{today:yyyyMMdd}:"))
            .Select(n => new { n.UserId, n.GroupKey }).ToListAsync(ct)).Select(n => (n.UserId, n.GroupKey)).ToHashSet();

        var due = new Dictionary<(string Key, string Currency, string Change, string Rate), List<Recipient>>();
        foreach (var u in users)
        {
            var mine = prefs[u.Id].ToList();
            if (!NotificationChannels.All.Any(c => Notifier.Resolve(mine, type, c, []).Enabled))
            {
                continue;
            }

            var threshold = NotificationThresholds.For(mine, type.Key);
            foreach (var currency in u.FavoriteCurrencies.Where(c => c != ExchangeRate.Uah))
            {
                var history = rates.Where(r => r.Currency == currency && r.Source == u.FxSource).OrderByDescending(r => r.RateDate).ToList();
                if (history is not [{ } last, { } previous, ..] || last.RateDate != today
                    || FxMath.Rate(last, u.FxRateSide) is not { } now1 || FxMath.Rate(previous, u.FxRateSide) is not { } before || before == 0)
                {
                    continue;
                }

                var change = (now1 - before) / before * 100;
                var key = $"fx.changed:{today:yyyyMMdd}:{currency}";
                if (Math.Abs(change) < threshold || already.Contains((u.Id, key)))
                {
                    continue;
                }

                var group = (key, currency, change.ToString("+0.0;-0.0", CultureInfo.InvariantCulture), now1.ToString("0.00", CultureInfo.InvariantCulture));
                (due.TryGetValue(group, out var list) ? list : due[group] = []).Add(new Recipient(u.Id));
            }
        }

        var sent = 0;
        foreach (var ((key, currency, change, rate), recipients) in due)
        {
            sent += (await Notifier.PublishAsync(db, new NotificationDraft(type.Key, "@notify.fx_changed", DedupKey: key, Args: [currency, change, rate]), recipients, now, ct)).Count;
        }

        return sent;
    }
}
