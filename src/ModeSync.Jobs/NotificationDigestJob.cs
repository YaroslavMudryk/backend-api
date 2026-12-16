using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>Щохвилини: відкладені сповіщення (тихі години, дайджести) і підсумки після паузи.</summary>
public sealed class NotificationDigestJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var (released, digests, summaries) = await NotificationDigest.RunAsync(db, time.GetUtcNow(), cancellationToken);
        run.Metric("released", released);
        run.Metric("digests", digests);
        run.Metric("pause_summaries", summaries);
        run.Summary = $"{released} released, {digests} digests, {summaries} pause summaries";
    }
}
