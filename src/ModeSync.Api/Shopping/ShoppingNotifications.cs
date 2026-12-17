using ModeSync.Domain.Shopping;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Shopping;

/// <summary>Сповіщення покупок: призначення на список і «куплено».</summary>
public static partial class ShoppingEndpoints
{
    private static async Task<List<Guid>> ResponsibleAsync(ModeSyncDbContext db, ShoppingList list, CancellationToken ct) => list.AssigneeMode switch
    {
        AssigneeMode.Users => [.. list.AssigneeUserIds],
        AssigneeMode.AllMembers => await ModuleNotifications.MembersAsync(db, list.LocationId, ct),
        _ => [],
    };

    /// <summary><c>shopping.assigned</c> новим відповідальним.</summary>
    private static async Task AssignedAsync(ModeSyncDbContext db, ShoppingList list, IReadOnlyCollection<Guid> before, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var after = await ResponsibleAsync(db, list, ct);
        var draft = new NotificationDraft("shopping.assigned", "@notify.shopping_assigned", await ModuleNotifications.NameAsync(db, actor, ct), "shopping_list", list.Id, Args: [list.Title]);
        await ModuleNotifications.SendAsync(db, draft, after.Except(before), list.LocationId, actor, now, ct);
    }

    /// <summary><c>shopping.item_bought</c> автору й відповідальним списку; покупки за хвилину — одним сповіщенням.</summary>
    private static async Task BoughtAsync(ModeSyncDbContext db, ShoppingItem item, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        var list = await db.ShoppingLists.FindAsync([item.ListId], ct);
        if (list is null)
        {
            return;
        }

        var responsible = await ResponsibleAsync(db, list, ct);
        List<Guid> to = list.Visibility == ShoppingListVisibility.Private ? [list.CreatedBy] : [list.CreatedBy, .. responsible];
        var draft = new NotificationDraft("shopping.item_bought", "@notify.shopping_item_bought", await ModuleNotifications.NameAsync(db, actor, ct),
            "shopping_list", list.Id, $"shopping.item_bought:{list.Id}", Args: [item.Name, list.Title]);
        await ModuleNotifications.SendAsync(db, draft, to, list.LocationId, actor, now, ct, responsible);
    }
}
