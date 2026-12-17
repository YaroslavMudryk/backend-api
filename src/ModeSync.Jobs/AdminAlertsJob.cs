using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Jobs;

/// <summary>Щохвилини: сповіщення адмінам про збої інтеграцій, ліміти й недоступний Redis.</summary>
public sealed class AdminAlertsJob(ModeSyncDbContext db, IConnectionMultiplexer redis, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var sent = await AdminAlerts.RunAsync(db, redis, time.GetUtcNow(), cancellationToken);
        run.Metric("admin_alerts", sent);
        run.Summary = $"{sent} admin alerts";
    }
}
