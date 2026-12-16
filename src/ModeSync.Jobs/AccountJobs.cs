using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>
/// Щодня о 03:45 UTC: видаляє прострочені refresh-токени (кожне оновлення сесії лишає один використаний)
/// і стирає IP-адреси старші за 30 днів (місто й країна лишаються).
/// </summary>
public sealed class AccountCleanupJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    public static readonly TimeSpan IpRetention = TimeSpan.FromDays(30);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        run.Metric("refresh_tokens_deleted", await db.RefreshTokens.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken));

        var ipCutoff = now - IpRetention;
        run.Metric("session_ips_cleared", await db.UserSessions.Where(s => s.Ip != null && s.IpUpdatedAt < ipCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Ip, (System.Net.IPAddress?)null), cancellationToken));
        run.Metric("event_ips_cleared", await db.SecurityEvents.Where(e => e.Ip != null && e.CreatedAt < ipCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Ip, (System.Net.IPAddress?)null), cancellationToken));
        run.Summary = $"Deleted {run.Metrics["refresh_tokens_deleted"]} expired refresh tokens";
    }
}
