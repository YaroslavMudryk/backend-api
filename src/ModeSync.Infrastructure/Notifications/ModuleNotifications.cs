using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Notifications;

/// <summary>
/// Сповіщення від модулів: отримувачі без автора дії, з фільтром «лише моє» для справ і покупок.
/// </summary>
public static class ModuleNotifications
{
    /// <summary>
    /// Надсилає <paramref name="draft"/> користувачам <paramref name="userIds"/>, крім <paramref name="actor"/>.
    /// <paramref name="responsible"/> — відповідальні: хто ввімкнув «лише моє», отримає сповіщення, лише якщо він серед них.
    /// </summary>
    public static async Task<int> SendAsync(
        ModeSyncDbContext db, NotificationDraft draft, IEnumerable<Guid> userIds, Guid? locationId, Guid? actor, DateTimeOffset now, CancellationToken ct,
        IReadOnlyCollection<Guid>? responsible = null)
    {
        var ids = userIds.Where(u => u != actor).Distinct().ToList();
        if (responsible is not null && ids.Count > 0)
        {
            var onlyMine = await db.UserNotificationSettings.Where(s => ids.Contains(s.UserId) && s.OnlyMine).Select(s => s.UserId).ToListAsync(ct);
            ids.RemoveAll(u => onlyMine.Contains(u) && !responsible.Contains(u));
        }

        return ids.Count == 0 ? 0 : (await Notifier.PublishAsync(db, draft, ids.Select(u => new Recipient(u, locationId)), now, ct)).Count;
    }

    /// <summary>Ім'я автора дії для тексту сповіщення.</summary>
    public static async Task<string?> NameAsync(ModeSyncDbContext db, Guid? userId, CancellationToken ct) =>
        userId is { } id ? await db.Users.IgnoreQueryFilters().Where(u => u.Id == id).Select(u => u.DisplayName).SingleOrDefaultAsync(ct) : null;

    /// <summary>Усі учасники локації.</summary>
    public static Task<List<Guid>> MembersAsync(ModeSyncDbContext db, Guid locationId, CancellationToken ct) =>
        db.LocationMembers.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).Where(m => m.LocationId == locationId).Select(m => m.UserId).ToListAsync(ct);
}
