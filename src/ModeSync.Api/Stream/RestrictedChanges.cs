using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Tasks;
using ModeSync.Domain.Comments;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Stream;

/// <summary>
/// Які записи з обмеженою видимістю бачить користувач: справи — за <see cref="TaskEndpoints.VisibleTo"/>,
/// коментарі до справ — за їхньою справою. Для SSE, повтору за <c>Last-Event-ID</c> і <c>/sync/changes</c>.
/// </summary>
public static class RestrictedChanges
{
    public static async Task<HashSet<Guid>> VisibleAsync(ModeSyncDbContext db, Guid userId, IEnumerable<(string EntityType, Guid EntityId)> changes, CancellationToken ct)
    {
        var list = changes.Distinct().ToList();
        var tasks = list.Where(c => c.EntityType == "task").Select(c => c.EntityId).ToList();
        var commentIds = list.Where(c => c.EntityType == "comment").Select(c => c.EntityId).ToList();
        var comments = commentIds.Count == 0 ? []
            : await db.Comments.IgnoreQueryFilters().Where(c => commentIds.Contains(c.Id) && c.TargetType == CommentTarget.Task)
                .Select(c => new { c.Id, c.TargetId }).ToListAsync(ct);
        var taskIds = tasks.Concat(comments.Select(c => c.TargetId)).Distinct().ToList();
        var visibleTasks = taskIds.Count == 0 ? []
            : (await db.Tasks.IgnoreQueryFilters().Where(t => taskIds.Contains(t.Id)).Where(TaskEndpoints.VisibleTo(userId)).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        return [.. tasks.Where(visibleTasks.Contains), .. comments.Where(c => visibleTasks.Contains(c.TargetId)).Select(c => c.Id)];
    }
}
