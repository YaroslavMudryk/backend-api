using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Reminders;

namespace ModeSync.Jobs;

/// <summary>Щохвилини: нагадування, час яких настав, стають сповіщеннями.</summary>
public sealed class ReminderDispatchJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var sent = await ReminderDispatcher.DispatchAsync(db, time.GetUtcNow(), null, cancellationToken);
        run.Metric("notifications_sent", sent);
        run.Summary = $"{sent} reminders sent";
    }
}
