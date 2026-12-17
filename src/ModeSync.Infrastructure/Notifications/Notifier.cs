using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Notifications;

/// <param name="Title">Текст або <c>@ключ</c> перекладу.</param>
/// <param name="DedupKey">Подія-джерело: те саме для того самого користувача протягом 60 с — одне сповіщення.</param>
/// <param name="Args">Аргументи для <c>@ключа</c> заголовка й тексту (<c>{0}</c>, <c>{1}</c>…).</param>
/// <param name="Once">З тим самим <c>DedupKey</c> — лише раз назавжди (прострочення, поріг бюджету, погода на добу).</param>
/// <param name="ListLocations">Додати до заголовка назви локацій користувача («Тривога: Квартира, Батьки»).</param>
public sealed record NotificationDraft(
    string TypeKey, string Title, string? Body = null, string? TargetType = null, Guid? TargetId = null, string? DedupKey = null,
    bool ForceInQuietHours = false, bool ListLocations = false, object[]? Args = null, bool Once = false);

public readonly record struct Recipient(Guid UserId, Guid? LocationId = null);

/// <summary>
/// Диспетчер сповіщень: для кожного отримувача — запис у центрі сповіщень (завжди) і доставки каналами за правилами
/// «обов'язкове адміна → локація → загальне → за замовчуванням», з тихими годинами, паузою, дайджестом і профілем
/// кожного пристрою. Доставки зі статусом <c>PENDING</c> далі надсилають канали.
/// </summary>
public static class Notifier
{
    public static readonly TimeSpan DedupWindow = TimeSpan.FromSeconds(60);

    public static async Task<List<Notification>> PublishAsync(
        ModeSyncDbContext db, NotificationDraft draft, IEnumerable<Recipient> recipients, DateTimeOffset now, CancellationToken ct)
    {
        var type = await db.NotificationTypes.AsNoTracking().SingleAsync(t => t.Key == draft.TypeKey, ct);
        var byUser = recipients.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(r => r.LocationId).OfType<Guid>().Distinct().Order().ToList());
        if (type.Policy == NotificationPolicy.Disabled || byUser.Count == 0)
        {
            return [];
        }

        var userIds = byUser.Keys.ToList();
        var since = draft.Once ? DateTimeOffset.MinValue : now - DedupWindow;
        var recent = draft.DedupKey is { } key
            ? (await db.Notifications.Where(n => userIds.Contains(n.UserId) && n.GroupKey == key && n.CreatedAt > since).Select(n => n.UserId).ToListAsync(ct)).ToHashSet()
            : [];
        var users = await db.Users.Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.Timezone, u.Language }).ToDictionaryAsync(u => u.Id, ct);
        var zones = users.ToDictionary(u => u.Key, u => LocalTime.Zone(u.Value.Timezone));
        var settings = await SettingsAsync(db, userIds, ct);
        var prefs = (await db.NotificationPreferences.Where(p => userIds.Contains(p.UserId)).ToListAsync(ct)).ToLookup(p => p.UserId);
        var sessions = (await db.UserSessions.Where(s => userIds.Contains(s.UserId) && s.RevokedAt == null).ToListAsync(ct)).ToLookup(s => s.UserId);
        var locationIds = byUser.Values.SelectMany(l => l).Distinct().ToList();
        var names = await db.Locations.IgnoreQueryFilters().Where(l => locationIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Name, ct);

        var created = new List<Notification>();
        foreach (var (userId, locations) in byUser)
        {
            if (recent.Contains(userId) || !zones.TryGetValue(userId, out var zone))
            {
                continue;
            }

            var listed = locations.Select(l => names.GetValueOrDefault(l)).OfType<string>().ToList();
            var notification = new Notification
            {
                UserId = userId,
                TypeKey = type.Key,
                LocationId = locations.Count == 1 ? locations[0] : null,
                Title = draft.ListLocations && listed.Count > 0 ? $"{Text(draft.Title, users[userId].Language, draft.Args)}: {string.Join(", ", listed)}" : Text(draft.Title, users[userId].Language, draft.Args),
                Body = draft.Body is null ? null : Text(draft.Body, users[userId].Language, draft.Args),
                TargetType = draft.TargetType,
                TargetId = draft.TargetId,
                GroupKey = draft.DedupKey ?? type.Key,
                CreatedAt = now,
            };
            db.Notifications.Add(notification);
            created.Add(notification);

            var mine = prefs[userId].ToList();
            var s = settings[userId];
            var paused = false;
            foreach (var channel in NotificationChannels.All)
            {
                var (enabled, delivery, muted) = Resolve(mine, type, channel, locations);
                var outcome = NotificationRules.Decide(type, enabled, delivery, muted, s, zone, now, draft.ForceInQuietHours);
                paused |= outcome.Reason == "paused";
                if (channel == NotificationChannels.Email)
                {
                    Add(db, notification, channel, null, outcome);
                    continue;
                }

                foreach (var session in sessions[userId])
                {
                    Add(db, notification, channel, session.Id, outcome.Decision == Decision.Skip || session.Shows(type, now) ? outcome : new(Decision.Skip, Reason: "device_off"));
                }
            }

            s.PausedCount += paused ? 1 : 0;
        }

        await db.SaveChangesAsync(ct);
        return created;
    }

    /// <summary>Налаштування користувачів; кому ще не створено — створюються з типовими значеннями.</summary>
    public static async Task<Dictionary<Guid, UserNotificationSettings>> SettingsAsync(ModeSyncDbContext db, List<Guid> userIds, CancellationToken ct)
    {
        var settings = await db.UserNotificationSettings.Where(s => userIds.Contains(s.UserId)).ToDictionaryAsync(s => s.UserId, ct);
        foreach (var id in userIds.Where(id => !settings.ContainsKey(id)))
        {
            settings[id] = new UserNotificationSettings { UserId = id };
            db.UserNotificationSettings.Add(settings[id]);
        }

        return settings;
    }

    /// <summary>Канал увімкнено, режим і приглушення: спершу налаштування локації (тип, потім група), далі загальні, далі типові адміна.</summary>
    public static (bool Enabled, DeliveryMode Delivery, DateTimeOffset? MutedUntil) Resolve(
        IReadOnlyCollection<NotificationPreference> prefs, NotificationType type, string channel, IReadOnlyCollection<Guid> locations)
    {
        var chain = locations.SelectMany(l => (NotificationPreference?[])[
                prefs.FirstOrDefault(p => p.LocationId == l && p.TypeKey == type.Key),
                prefs.FirstOrDefault(p => p.LocationId == l && p.TypeKey == null && p.Group == type.Group)])
            .Append(prefs.FirstOrDefault(p => p.LocationId == null && p.TypeKey == type.Key))
            .Append(prefs.FirstOrDefault(p => p.LocationId == null && p.TypeKey == null && p.Group == type.Group))
            .OfType<NotificationPreference>().ToList();
        var channels = type.Policy == NotificationPolicy.Mandatory ? type.DefaultChannels : chain.Select(p => p.Channels).FirstOrDefault(c => c is not null) ?? type.DefaultChannels;
        var delivery = chain.Select(p => p.Delivery).FirstOrDefault(d => d is not null) ?? type.DefaultDelivery;

        // Приглушено, лише якщо приглушені всі локації, яких стосується сповіщення.
        var mutes = locations.Select(l => prefs.FirstOrDefault(p => p.LocationId == l && p.TypeKey == null && p.Group == null)?.MutedUntil).ToList();
        var muted = mutes.Count > 0 && mutes.All(m => m is not null) ? mutes.Min() : null;
        return (channels.Contains(channel), delivery, muted);
    }

    /// <summary>Текст, що починається з <c>@</c>, — ключ перекладу: кожен отримує його своєю мовою.</summary>
    private static string Text(string value, string language, object[]? args) => value.StartsWith('@') ? Messages.Text(value[1..], language, args ?? []) : value;

    private static void Add(ModeSyncDbContext db, Notification n, string channel, Guid? session, Outcome outcome) =>
        db.NotificationDeliveries.Add(new NotificationDelivery
        {
            NotificationId = n.Id,
            UserId = n.UserId,
            Channel = channel,
            SessionId = session,
            Status = outcome.Decision switch { Decision.Send => DeliveryStatus.Pending, Decision.Defer => DeliveryStatus.Deferred, _ => DeliveryStatus.Skipped },
            ScheduledFor = outcome.At,
            Error = outcome.Reason,
        });
}
