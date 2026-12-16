using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Sync;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>
/// Щодня: журнал змін і оброблені операції старші за 90 днів видаляються (далі клієнт робить повну пересинхронізацію),
/// нерозв'язані конфлікти після 30 днів закриваються на користь поточної версії.
/// </summary>
public sealed class SyncCleanupJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var cutoff = now.AddDays(-EntityChange.RetentionDays);
        var changes = await db.EntityChanges.Where(c => c.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        var ops = await db.SyncOps.Where(o => o.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
        var closed = await db.SyncConflicts.Where(c => c.Status == SyncConflictStatus.Open && c.ExpiresAt <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, SyncConflictStatus.AutoClosed).SetProperty(c => c.ResolvedAt, now), cancellationToken);
        run.Metric("entity_changes_deleted", changes);
        run.Metric("sync_ops_deleted", ops);
        run.Metric("conflicts_auto_closed", closed);
        run.Summary = $"{changes} changes, {ops} ops deleted; {closed} conflicts auto-closed";
    }
}
