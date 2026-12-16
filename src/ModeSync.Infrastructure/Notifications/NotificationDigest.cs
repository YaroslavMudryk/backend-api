using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Notifications;

/// <summary>
/// Відкладені доставки, час яких настав (кінець тихих годин, година дайджесту): одна — як є, кілька в одному каналі
/// на одному пристрої — одне повідомлення-дайджест. Після паузи — одне підсумкове сповіщення.
/// </summary>
public static class NotificationDigest
{
    public const int DigestLines = 5;

    public static async Task<(int Released, int Digests, int Summaries)> RunAsync(ModeSyncDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.NotificationDeliveries.Where(d => d.Status == DeliveryStatus.Deferred && d.ScheduledFor <= now).ToListAsync(ct);
        var userIds = due.Select(d => d.UserId).Distinct().ToList();
        var languages = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Language, ct);
        var ids = due.Select(d => d.NotificationId).Distinct().ToList();
        var titles = await db.Notifications.Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Title, ct);
        var (released, digests) = (0, 0);
        foreach (var group in due.GroupBy(d => (d.UserId, d.Channel, d.SessionId)))
        {
            var items = group.OrderBy(d => d.NotificationId).ToList();
            if (items.Count == 1)
            {
                (items[0].Status, items[0].ScheduledFor) = (DeliveryStatus.Pending, now);
                released++;
                continue;
            }

            foreach (var item in items)
            {
                (item.Status, item.Error) = (DeliveryStatus.Skipped, "in_digest");
            }

            var lines = items.Select(d => titles.GetValueOrDefault(d.NotificationId)).OfType<string>().ToList();
            db.NotificationDeliveries.Add(new NotificationDelivery
            {
                NotificationId = items[^1].NotificationId,
                UserId = group.Key.UserId,
                Channel = group.Key.Channel,
                SessionId = group.Key.SessionId,
                Status = DeliveryStatus.Pending,
                ScheduledFor = now,
                Title = Messages.Text("notify.digest", languages.GetValueOrDefault(group.Key.UserId), items.Count),
                Body = string.Join("\n", lines.Take(DigestLines)) + (lines.Count > DigestLines ? "\n…" : ""),
            });
            digests++;
        }

        await db.SaveChangesAsync(ct);

        var ended = await db.UserNotificationSettings.Where(s => s.PauseUntil <= now).ToListAsync(ct);
        var summaries = 0;
        foreach (var s in ended)
        {
            var count = s.PausedCount;
            (s.PauseUntil, s.PausedCount) = (null, 0);
            await db.SaveChangesAsync(ct);
            if (count > 0)
            {
                var language = await db.Users.Where(u => u.Id == s.UserId).Select(u => u.Language).SingleAsync(ct);
                await Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.PauseSummary, Messages.Text("notify.pause_summary", language, count)), [new(s.UserId)], now, ct);
                summaries++;
            }
        }

        return (released, digests, summaries);
    }
}
