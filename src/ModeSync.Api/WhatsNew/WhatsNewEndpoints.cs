using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Stream;
using ModeSync.Application;
using ModeSync.Domain.Sync;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.WhatsNew;

public sealed record WhatsNewItem(long Seq, string Type, string EntityType, Guid EntityId, Guid LocationId, Guid UserId, JsonNode? Changes, DateTimeOffset At, bool Unseen);

public sealed record WhatsNewCount(Guid LocationId, int Unseen);

public sealed record WhatsNewResponse(IReadOnlyList<WhatsNewItem> Items, IReadOnlyList<WhatsNewCount> Locations, int TotalUnseen);

public sealed record SeenRequest(Guid? LocationId = null);

/// <summary>
/// «Що нового»: чужі дії в моїх локаціях за останні 2 доби (з журналу змін), непереглянуті — новіші за мою позначку.
/// Позначка серверна, тож перегляд на одному пристрої обнуляє лічильник на всіх.
/// </summary>
public static class WhatsNewEndpoints
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(2);

    private const int MaxItems = 200;

    public static void MapWhatsNewEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/me/whats-new").WithTags("WhatsNew");
        group.MapGet("", Get);
        group.MapPost("/seen", Seen);
    }

    /// <summary>Кількість непереглянутих подій у кожній моїй локації (для чипів на головному екрані).</summary>
    /// <remarks>Рахується в базі одним запитом; приватні записи (зазвичай їх мало) перевіряються окремо.</remarks>
    public static async Task<Dictionary<Guid, int>> UnseenAsync(ModeSyncDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Window;
        var unseen = db.EntityChanges.AsNoTracking()
            .Where(c => c.CreatedAt >= since && c.UserId != null && c.UserId != userId)
            .Where(c => db.LocationMembers.Any(m => m.UserId == userId && m.LocationId == c.LocationId))
            .Where(c => !db.SeenMarkers.Any(s => s.UserId == userId && s.LocationId == c.LocationId && s.LastSeenAt >= c.CreatedAt));
        var rows = await unseen.GroupBy(c => new { c.LocationId, Id = c.Restricted ? (Guid?)c.EntityId : null, Type = c.Restricted ? c.EntityType : null })
            .Select(g => new { g.Key.LocationId, g.Key.Id, g.Key.Type, Count = g.Count() }).ToListAsync(ct);
        var restricted = rows.Where(r => r.Id is not null).ToList();
        var visible = restricted.Count == 0 ? [] : await RestrictedChanges.VisibleAsync(db, userId, restricted.Select(r => (r.Type!, r.Id!.Value)), ct);
        return rows.Where(r => r.Id is null || visible.Contains(r.Id.Value))
            .GroupBy(r => r.LocationId!.Value).ToDictionary(g => g.Key, g => g.Sum(r => r.Count));
    }

    private static async Task<WhatsNewResponse> Get(
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "location_id")] Guid? locationId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var feed = await FeedAsync(db, me.UserId!.Value, locationId, time.GetUtcNow(), ct);
        var counts = feed.Where(i => i.Unseen).GroupBy(i => i.LocationId).Select(g => new WhatsNewCount(g.Key, g.Count())).ToList();
        return new([.. feed.Take(MaxItems)], counts, counts.Sum(c => c.Unseen));
    }

    /// <summary>Позначити переглянутим усе до цього моменту: в одній локації або в усіх.</summary>
    private static async Task<IResult> Seen(SeenRequest? request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var locations = await db.LocationMembers.Where(m => m.UserId == userId && (request == null || request.LocationId == null || m.LocationId == request.LocationId))
            .Select(m => m.LocationId).ToListAsync(ct);
        if (request?.LocationId is not null && locations.Count == 0)
        {
            throw new AppException(ErrorKind.NotFound, "location_not_found");
        }

        var now = time.GetUtcNow();
        var markers = await db.SeenMarkers.Where(m => m.UserId == userId && locations.Contains(m.LocationId)).ToListAsync(ct);
        foreach (var location in locations)
        {
            if (markers.FirstOrDefault(m => m.LocationId == location) is { } marker)
            {
                marker.LastSeenAt = now;
            }
            else
            {
                db.SeenMarkers.Add(new SeenMarker { UserId = userId, LocationId = location, LastSeenAt = now });
            }
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    // ponytail: стрічка рахується з журналу на кожен запит; матеріалізувати лічильники, якщо за 2 доби подій стане тисячі.
    private static async Task<List<WhatsNewItem>> FeedAsync(ModeSyncDbContext db, Guid userId, Guid? locationId, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - Window;
        var locations = await db.LocationMembers.Where(m => m.UserId == userId && (locationId == null || m.LocationId == locationId))
            .Select(m => (Guid?)m.LocationId).ToListAsync(ct);
        var markers = await db.SeenMarkers.Where(m => m.UserId == userId).ToDictionaryAsync(m => m.LocationId, m => m.LastSeenAt, ct);
        var rows = await db.EntityChanges.AsNoTracking()
            .Where(c => locations.Contains(c.LocationId) && c.CreatedAt >= since && c.UserId != null && c.UserId != userId)
            .OrderByDescending(c => c.Seq).ToListAsync(ct);
        var visible = await RestrictedChanges.VisibleAsync(db, userId, rows.Where(c => c.Restricted).Select(c => (c.EntityType, c.EntityId)), ct);
        return [.. rows.Where(c => !c.Restricted || visible.Contains(c.EntityId)).Select(c => new WhatsNewItem(
            c.Seq, c.Type, c.EntityType, c.EntityId, c.LocationId!.Value, c.UserId!.Value, c.Changes is null ? null : JsonNode.Parse(c.Changes), c.CreatedAt,
            c.CreatedAt > markers.GetValueOrDefault(c.LocationId!.Value, DateTimeOffset.MinValue)))];
    }
}
