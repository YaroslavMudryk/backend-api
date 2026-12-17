using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Announcements;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>Щохвилини закриває голосування з дедлайном, що минув, і визначає переможця.</summary>
public sealed class PollCloseJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var due = await db.Polls.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).Include(p => p.Options).Include(p => p.Votes)
            .Where(p => p.Status == PollStatus.Open && p.ClosesAt <= now).ToListAsync(cancellationToken);
        foreach (var poll in due)
        {
            poll.Close(now);
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var poll in due)
        {
            await SocialNotifications.PollResultAsync(db, poll, null, now, cancellationToken);
        }

        run.Metric("polls_closed", due.Count);
        run.Summary = $"{due.Count} polls closed";
    }
}
