using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>
/// Щодня о 03:45 UTC: видаляє прострочені refresh-токени (кожне оновлення сесії лишає один використаний)
/// стирає IP-адреси старші за 30 днів (місто й країна лишаються) і видаляє записи журналу безпеки старші за 180 днів.
/// </summary>
public sealed class AccountCleanupJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    public static readonly TimeSpan IpRetention = TimeSpan.FromDays(30);

    public static readonly TimeSpan SecurityEventRetention = TimeSpan.FromDays(180);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        run.Metric("refresh_tokens_deleted", await db.RefreshTokens.Where(t => t.ExpiresAt < now).ExecuteDeleteAsync(cancellationToken));

        var ipCutoff = now - IpRetention;
        run.Metric("session_ips_cleared", await db.UserSessions.Where(s => s.Ip != null && s.IpUpdatedAt < ipCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Ip, (System.Net.IPAddress?)null), cancellationToken));
        run.Metric("event_ips_cleared", await db.SecurityEvents.Where(e => e.Ip != null && e.CreatedAt < ipCutoff)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Ip, (System.Net.IPAddress?)null), cancellationToken));
        var eventCutoff = now - SecurityEventRetention;
        run.Metric("security_events_deleted", await db.SecurityEvents.Where(e => e.CreatedAt < eventCutoff).ExecuteDeleteAsync(cancellationToken));
        run.Summary = $"Deleted {run.Metrics["refresh_tokens_deleted"]} expired refresh tokens, {run.Metrics["security_events_deleted"]} old security events";
    }
}

/// <summary>Кожні 5 хв знімає блокування, строк яких минув, і пише <c>ACCOUNT_UNBLOCKED</c> від системи.</summary>
public sealed class UnblockAccountsJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var users = await db.Users.Where(u => u.Status == UserStatus.Blocked && u.BlockedUntil <= now).ToListAsync(cancellationToken);
        foreach (var user in users)
        {
            db.SecurityEvents.Add(new SecurityEvent
            {
                UserId = user.Id,
                Type = SecurityEventType.AccountUnblocked,
                Actor = SecurityActor.System,
                Details = System.Text.Json.JsonSerializer.Serialize(new { blocked_until = user.BlockedUntil }),
                CreatedAt = now,
            });
            (user.Status, user.BlockedReason, user.BlockedUntil, user.BlockedBy) = (UserStatus.Active, null, null, null);
        }

        await db.SaveChangesAsync(cancellationToken);
        run.Metric("unblocked", users.Count);
        run.Summary = $"Unblocked {users.Count} accounts";
    }
}
