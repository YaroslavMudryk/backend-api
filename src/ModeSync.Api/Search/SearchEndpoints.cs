using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Api.Calendar;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Api.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Search;

/// <param name="Kind">TASK, EVENT, SHOPPING_ITEM або RECIPE.</param>
/// <param name="ParentId">Для позиції покупок — її список.</param>
public sealed record SearchHit(string Kind, Guid Id, string Title, string? Subtitle, Guid? LocationId, Guid? ParentId, DateTimeOffset? At);

/// <summary>
/// Глобальний пошук верхньої панелі: справи, події, покупки й рецепти, які користувач і так бачить
/// (фільтр локацій і видимості той самий, що в списках модулів).
/// </summary>
public static class SearchEndpoints
{
    public static void MapSearchEndpoints(this RouteGroupBuilder api) => api.MapGet("/search", Search).WithTags("Search");

    private static async Task<List<SearchHit>> Search(string? q, int? limit, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var text = q?.Trim() ?? "";
        if (text.Length < 2)
        {
            throw LocationAccess.Invalid("q", "too_short");
        }

        var take = Math.Clamp(limit ?? 5, 1, 20);
        var like = "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var userId = me.UserId!.Value;

        var tasks = await db.Tasks.AsNoTracking().Where(TaskEndpoints.VisibleTo(userId))
            .Where(t => EF.Functions.ILike(t.Title, like) || (t.Description != null && EF.Functions.ILike(t.Description, like)))
            .OrderByDescending(t => t.UpdatedAt).Take(take)
            .Select(t => new SearchHit("TASK", t.Id, t.Title, t.PlaceText, t.LocationId, null, t.DueAt)).ToListAsync(ct);
        var events = await db.Events.AsNoTracking().Where(CalendarEndpoints.VisibleTo(me))
            .Where(e => EF.Functions.ILike(e.Title, like))
            .OrderByDescending(e => e.StartsAt).Take(take)
            .Select(e => new SearchHit("EVENT", e.Id, e.Title, null, e.LocationId, null, e.StartsAt)).ToListAsync(ct);
        var lists = db.ShoppingLists.Where(ShoppingEndpoints.VisibleTo(userId));
        var items = await db.ShoppingItems.AsNoTracking()
            .Where(i => EF.Functions.ILike(i.Name, like))
            .Join(lists, i => i.ListId, l => l.Id, (i, l) => new { i, l.Title })
            .OrderByDescending(x => x.i.UpdatedAt).Take(take)
            .Select(x => new SearchHit("SHOPPING_ITEM", x.i.Id, x.i.Name, x.Title, x.i.LocationId, x.i.ListId, null)).ToListAsync(ct);
        var recipes = await db.Recipes.AsNoTracking()
            .Where(r => EF.Functions.ILike(r.Title, like))
            .OrderBy(r => r.Title).Take(take)
            .Select(r => new SearchHit("RECIPE", r.Id, r.Title, null, r.LocationId, null, null)).ToListAsync(ct);
        return [.. tasks, .. events, .. items, .. recipes];
    }
}
