using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>
/// Кожні 5 хв знову відкриває повторювані справи, чий наступний повтор настав (північ у часовому поясі локації):
/// статус <c>TODO</c>, підпункти й відмітки кімнат скидаються.
/// </summary>
public sealed class TaskRecurrenceJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    private static readonly string[] AllLocations = [ModeSyncDbContext.LocationFilter];

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var ids = await db.Tasks.IgnoreQueryFilters(AllLocations)
            .Where(t => t.Status == TaskState.Done && t.ReopensAt <= now).Select(t => t.Id).ToListAsync(cancellationToken);
        if (ids.Count > 0)
        {
            await db.TaskSteps.Where(s => ids.Contains(s.TaskId) && s.IsDone)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDone, false).SetProperty(x => x.Version, x => x.Version + 1).SetProperty(x => x.UpdatedAt, now), cancellationToken);
            await db.TaskZones.Where(z => ids.Contains(z.TaskId))
                .ExecuteUpdateAsync(s => s.SetProperty(z => z.CompletedAt, (DateTimeOffset?)null).SetProperty(z => z.CompletedBy, (Guid?)null), cancellationToken);
            await db.TaskAssignees.Where(a => ids.Contains(a.TaskId) && a.CompletedAt != null)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.CompletedAt, (DateTimeOffset?)null), cancellationToken);
            await db.Tasks.IgnoreQueryFilters(AllLocations).Where(t => ids.Contains(t.Id))
                .ExecuteUpdateAsync(
                    s => s.SetProperty(t => t.Status, TaskState.Todo)
                        .SetProperty(t => t.ReopensAt, (DateTimeOffset?)null)
                        .SetProperty(t => t.CompletedAt, (DateTimeOffset?)null)
                        .SetProperty(t => t.CompletedBy, (Guid?)null)
                        .SetProperty(t => t.Version, t => t.Version + 1)
                        .SetProperty(t => t.UpdatedAt, now),
                    cancellationToken);
        }

        run.Metric("reopened", ids.Count);
        run.Summary = $"Reopened {ids.Count} recurring tasks";
    }
}
