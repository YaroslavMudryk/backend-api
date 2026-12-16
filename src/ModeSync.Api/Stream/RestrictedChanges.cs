using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Shopping;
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
        var listIds = list.Where(c => c.EntityType == "shopping_list").Select(c => c.EntityId).ToList();
        var itemIds = list.Where(c => c.EntityType == "shopping_item").Select(c => c.EntityId).ToList();
        var items = itemIds.Count == 0 ? []
            : await db.ShoppingItems.IgnoreQueryFilters().Where(i => itemIds.Contains(i.Id)).Select(i => new { i.Id, i.ListId }).ToListAsync(ct);
        var allLists = listIds.Concat(items.Select(i => i.ListId)).Distinct().ToList();
        var visibleLists = allLists.Count == 0 ? []
            : (await db.ShoppingLists.IgnoreQueryFilters().Where(l => allLists.Contains(l.Id)).Where(ShoppingEndpoints.VisibleTo(userId)).Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        return
        [
            .. tasks.Where(visibleTasks.Contains),
            .. comments.Where(c => visibleTasks.Contains(c.TargetId)).Select(c => c.Id),
            .. listIds.Where(visibleLists.Contains),
            .. items.Where(i => visibleLists.Contains(i.ListId)).Select(i => i.Id),
        ];
    }
}
