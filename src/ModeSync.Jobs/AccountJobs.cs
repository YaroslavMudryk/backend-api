using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>Щодня о 03:45 UTC: видаляє прострочені refresh-токени (кожне оновлення сесії лишає один використаний).</summary>
public sealed class AccountCleanupJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        run.Metric("refresh_tokens_deleted", await db.RefreshTokens.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken));
        run.Summary = $"Deleted {run.Metrics["refresh_tokens_deleted"]} expired refresh tokens";
    }
}
