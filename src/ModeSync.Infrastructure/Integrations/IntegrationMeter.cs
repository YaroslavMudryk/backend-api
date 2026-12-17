using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ModeSync.Domain.Integrations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Integrations;

/// <summary>
/// Облік запитів до зовнішніх джерел у <c>integration_usage</c> і стан у <c>integrations</c>.
/// Запит рахується до відправлення: так ліміт не перевищують ні помилки, ні повтори, ні кілька вузлів одночасно.
/// </summary>
public sealed partial class IntegrationMeter(ModeSyncDbContext db, TimeProvider time, ILogger<IntegrationMeter> logger)
{
    /// <summary>Стан інтеграції; рядок створюється при першому зверненні.</summary>
    public async Task<Integration> StateAsync(string key, string name, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO integrations (key, name, status, consecutive_failures) VALUES ({key}, {name}, 'Ok', 0) ON CONFLICT DO NOTHING", ct);
        return await db.Integrations.AsNoTracking().SingleAsync(i => i.Key == key, ct);
    }

    /// <summary>
    /// Атомарно займає право на запит, якщо від попереднього минуло щонайменше <paramref name="minInterval"/>
    /// (дотримання <c>min_interval_seconds</c>, зокрема між вузлами).
    /// </summary>
    public async Task<bool> TryStartAsync(string key, string name, TimeSpan minInterval, DateTimeOffset now, CancellationToken ct)
    {
        await StateAsync(key, name, ct);
        var seconds = (int)minInterval.TotalSeconds;
        var notBefore = now - minInterval;
        return await db.Integrations
            .Where(i => i.Key == key && i.Status != IntegrationStatus.Disabled && (i.LastRequestAt == null || i.LastRequestAt <= notBefore))
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.LastRequestAt, now).SetProperty(i => i.MinIntervalSeconds, seconds), ct) > 0;
    }

    /// <summary>
    /// Атомарно додає запит у вікно, якщо там менше за <paramref name="cap"/>. Вимкнена адміном інтеграція не робить запитів,
    /// а з інтервалом адміна — не частіше за нього. Ліміт запам'ятовується для «використано N %».
    /// </summary>
    public async Task<bool> TryCountAsync(string key, UsageGranularity granularity, DateTimeOffset bucket, int cap, CancellationToken ct)
    {
        if (await db.Integrations.AnyAsync(i => i.Key == key && i.Status == IntegrationStatus.Disabled, ct))
        {
            return false;
        }

        if (cap < int.MaxValue)
        {
            var now = time.GetUtcNow();
            var claimed = await db.Integrations
                .Where(i => i.Key == key && (i.AdminIntervalSeconds == null || i.LastRequestAt == null || i.LastRequestAt <= now.AddSeconds(-i.AdminIntervalSeconds.Value)))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.LastRequestAt, now).SetProperty(i => i.UsageLimit, cap).SetProperty(i => i.UsageGranularity, granularity), ct);
            if (claimed == 0 && await db.Integrations.AnyAsync(i => i.Key == key, ct))
            {
                return false;
            }
        }

        var name = granularity.ToString();
        var counted = await db.Database.SqlQuery<int>($"""
            INSERT INTO integration_usage (integration_key, bucket_start, granularity, requests, errors, rate_limited)
            SELECT {key}, {bucket}, {name}, 1, 0, 0 WHERE {cap} > 0
            ON CONFLICT (integration_key, bucket_start, granularity)
            DO UPDATE SET requests = integration_usage.requests + 1 WHERE integration_usage.requests < {cap}
            RETURNING requests AS "Value"
            """).ToListAsync(ct);
        return counted.Count > 0;
    }

    public Task<int> UsedAsync(string key, UsageGranularity granularity, DateTimeOffset bucket, CancellationToken ct) =>
        db.IntegrationUsages.Where(u => u.IntegrationKey == key && u.Granularity == granularity && u.BucketStart == bucket)
            .Select(u => u.Requests).FirstOrDefaultAsync(ct);

    public async Task SucceededAsync(string key, DateTimeOffset now, int? quotaRemaining = null, DateTimeOffset? quotaResetsAt = null, CancellationToken ct = default)
    {
        var status = IntegrationHealth.AfterSuccess((await db.Integrations.AsNoTracking().SingleAsync(i => i.Key == key, ct)).Status);
        await db.Integrations.Where(i => i.Key == key).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.Status, status)
            .SetProperty(i => i.LastSuccessAt, now)
            .SetProperty(i => i.ConsecutiveFailures, 0)
            .SetProperty(i => i.QuotaRemaining, i => quotaRemaining.HasValue ? quotaRemaining : i.QuotaRemaining)
            .SetProperty(i => i.QuotaResetsAt, i => quotaResetsAt ?? i.QuotaResetsAt), ct);
    }

    /// <summary>Ключ не має потрібного тарифу: попередження адмінам не частіше разу на добу.</summary>
    public async Task PlanRequiredAsync(string key, string title, string error, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - TimeSpan.FromDays(1);
        if (await db.IntegrationIncidents.AnyAsync(i => i.IntegrationKey == key && i.Error != null && i.Error.StartsWith(title) && i.CreatedAt > since, ct))
        {
            return;
        }

        db.IntegrationIncidents.Add(new IntegrationIncident { IntegrationKey = key, Status = IntegrationStatus.Degraded, Error = $"{title}. {error}", CreatedAt = now });
        await db.SaveChangesAsync(ct);
    }

    public async Task FailedAsync(
        string key, UsageGranularity granularity, DateTimeOffset bucket, DateTimeOffset now, string error, bool rateLimited, DateTimeOffset? pausedUntil, CancellationToken ct)
    {
        await db.IntegrationUsages.Where(u => u.IntegrationKey == key && u.Granularity == granularity && u.BucketStart == bucket)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Errors, u => u.Errors + 1).SetProperty(u => u.RateLimited, u => u.RateLimited + (rateLimited ? 1 : 0)), ct);
        var message = error.Length > 1000 ? error[..1000] : error;
        await db.Integrations.Where(i => i.Key == key).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.LastFailureAt, now)
            .SetProperty(i => i.LastError, message)
            .SetProperty(i => i.ConsecutiveFailures, i => i.ConsecutiveFailures + 1)
            .SetProperty(i => i.PausedUntil, i => pausedUntil ?? i.PausedUntil), ct);
        var state = await db.Integrations.AsNoTracking().SingleAsync(i => i.Key == key, ct);
        var status = IntegrationHealth.AfterFailure(state.Status, state.ConsecutiveFailures);
        if (status == state.Status)
        {
            return;
        }

        await db.Integrations.Where(i => i.Key == key).ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, status), ct);
        // Умова в UPDATE — щоб два вузли не повідомили про ту саму проблему двічі.
        var notBefore = now - IntegrationHealth.AlertEvery;
        if (IntegrationHealth.ShouldAlertAdmins(state.Status, status, state.AdminAlertedAt, now)
            && await db.Integrations.Where(i => i.Key == key && (i.AdminAlertedAt == null || i.AdminAlertedAt <= notBefore))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.AdminAlertedAt, now), ct) > 0)
        {
            db.IntegrationIncidents.Add(new IntegrationIncident { IntegrationKey = key, Status = status, Error = message, CreatedAt = now });
            await db.SaveChangesAsync(ct);
            IntegrationDown(logger, key, status, message);
        }
    }

    [LoggerMessage(LogLevel.Error, "Integration {IntegrationKey} is {IntegrationStatus}: {IntegrationError}")]
    private static partial void IntegrationDown(ILogger logger, string integrationKey, IntegrationStatus integrationStatus, string integrationError);
}
