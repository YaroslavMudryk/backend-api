using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Infrastructure.Integrations;

/// <summary>
/// Сповіщення адмінам без відкриття адмінки: збої інтеграцій, використання ліміту понад 80 %, недоступний Redis,
/// падіння фонових задач. Про ту саму проблему — не частіше разу на 30 хв (і між вузлами).
/// </summary>
public static class AdminAlerts
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30);

    public const double UsageThreshold = 0.8;

    /// <returns><c>true</c>, якщо сповіщення надіслано (а не притримано, бо таке вже було менш ніж 30 хв тому).</returns>
    public static async Task<bool> TrySendAsync(ModeSyncDbContext db, string key, string typeKey, string title, string? body, DateTimeOffset now, CancellationToken ct)
    {
        var notBefore = now - Every;
        var claimed = await db.Database.SqlQuery<string>($"""
            INSERT INTO admin_alerts (key, sent_at) VALUES ({key}, {now})
            ON CONFLICT (key) DO UPDATE SET sent_at = EXCLUDED.sent_at WHERE admin_alerts.sent_at <= {notBefore}
            RETURNING key AS "Value"
            """).ToListAsync(ct);
        if (claimed.Count == 0)
        {
            return false;
        }

        await SendAsync(db, typeKey, title, body, now, ct);
        return true;
    }

    public static async Task SendAsync(ModeSyncDbContext db, string typeKey, string title, string? body, DateTimeOffset now, CancellationToken ct)
    {
        var admins = await db.Users.Where(u => u.SystemRole == SystemRole.Admin && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        await Notifier.PublishAsync(db, new NotificationDraft(typeKey, title, body, TargetType: "admin"), admins.Select(a => new Recipient(a)), now, ct);
    }

    /// <summary>Один прохід перевірок (щохвилини).</summary>
    public static async Task<int> RunAsync(ModeSyncDbContext db, IConnectionMultiplexer redis, DateTimeOffset now, CancellationToken ct)
    {
        var sent = 0;

        // Збої інтеграцій: IntegrationMeter уже притримує їх до разу на 30 хв і пише інцидент.
        foreach (var incident in await db.IntegrationIncidents.Where(i => i.DeliveredAt == null).OrderBy(i => i.CreatedAt).ToListAsync(ct))
        {
            await SendAsync(db, NotificationCatalog.IntegrationFailing, $"{incident.IntegrationKey}: {incident.Status.ToString().ToUpperInvariant()}", incident.Error, now, ct);
            incident.DeliveredAt = now;
            await db.SaveChangesAsync(ct);
            sent++;
        }

        foreach (var (key, used, limit) in await UsageAsync(db, now, ct))
        {
            if (used >= limit * UsageThreshold
                && await TrySendAsync(db, $"usage:{key}", NotificationCatalog.IntegrationFailing, $"{key}: {used * 100 / limit} %", $"{used} / {limit}", now, ct))
            {
                sent++;
            }
        }

        try
        {
            await redis.GetDatabase().PingAsync().WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
        catch (Exception e) when (e is RedisException or TimeoutException)
        {
            sent += await TrySendAsync(db, "health:redis", NotificationCatalog.AdminAlert, "Redis", e.Message, now, ct) ? 1 : 0;
        }

        return sent;
    }

    /// <summary>Використання поточного вікна ліміту кожної інтеграції, де ліміт відомий.</summary>
    public static async Task<List<(string Key, int Used, int Limit)>> UsageAsync(ModeSyncDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var limited = await db.Integrations.AsNoTracking().Where(i => i.UsageLimit > 0 && i.UsageGranularity != null).ToListAsync(ct);
        var result = new List<(string, int, int)>();
        foreach (var i in limited)
        {
            var bucket = Bucket(i.UsageGranularity!.Value, now);
            var used = await db.IntegrationUsages.Where(u => u.IntegrationKey == i.Key && u.Granularity == i.UsageGranularity && u.BucketStart == bucket)
                .Select(u => u.Requests).FirstOrDefaultAsync(ct);
            result.Add((i.Key, used, i.UsageLimit!.Value));
        }

        return result;
    }

    public static DateTimeOffset Bucket(UsageGranularity granularity, DateTimeOffset now)
    {
        var utc = now.ToUniversalTime();
        return granularity switch
        {
            UsageGranularity.Minute => new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, TimeSpan.Zero),
            UsageGranularity.Hour => new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero),
            _ => new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero),
        };
    }
}
