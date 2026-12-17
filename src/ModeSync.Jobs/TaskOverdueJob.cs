using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>
/// Кожні 5 хв: <c>task.overdue</c> для справ, термін яких минув за останню добу, — відповідальним, без них автору; раз на термін.
/// </summary>
public sealed class TaskOverdueJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var tasks = await db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).Include(t => t.Assignees)
            .Where(t => t.Status == TaskState.Todo && t.DueAt < now && t.DueAt > now.AddDays(-1)).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var task in tasks)
        {
            List<Guid> to = task.AssigneeOrder != AssigneeOrder.Fixed
                ? (task.CurrentAssigneeId is { } c ? [c] : [])
                : task.AssigneeMode switch
                {
                    AssigneeMode.Users => [.. task.Assignees.Where(a => a.CompletedAt == null).Select(a => a.UserId)],
                    AssigneeMode.AllMembers => await db.LocationMembers.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter])
                        .Where(m => m.LocationId == task.LocationId && m.Role >= LocationRole.Member).Select(m => m.UserId).ToListAsync(cancellationToken),
                    _ => [],
                };
            var draft = new NotificationDraft("task.overdue", "@notify.task_overdue", TargetType: "task", TargetId: task.Id,
                DedupKey: $"task.overdue:{task.Id}:{task.DueAt:O}", Once: true, Args: [task.Title]);
            sent += await ModuleNotifications.SendAsync(db, draft, to.Count > 0 ? to : [task.CreatedBy], task.LocationId, null, now, cancellationToken);
        }

        run.Metric("sent", sent);
        run.Summary = $"Overdue notifications: {sent}";
    }
}
