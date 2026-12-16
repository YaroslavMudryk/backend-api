using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Locations;

public sealed record ZoneRequest(string? Name = null, string? Icon = null);

/// <param name="ZoneIds">Склад групи; ігнорується, коли <c>includes_all</c>.</param>
public sealed record ZoneGroupRequest(string? Name = null, bool? IncludesAll = null, IReadOnlyList<Guid>? ZoneIds = null);

public sealed record ZoneGroupResponse(Guid Id, string Name, bool IncludesAll, IReadOnlyList<Guid> ZoneIds)
{
    /// <summary>Для <c>includes_all</c> <c>zone_ids</c> — усі поточні зони локації.</summary>
    public static ZoneGroupResponse From(ZoneGroup g, IEnumerable<Guid> allZoneIds) =>
        new(g.Id, g.Name, g.IncludesAll, g.IncludesAll ? allZoneIds.ToList() : g.Zones.Select(z => z.Id).ToList());
}

/// <summary>Кімнати й групи зон. Змінювати можуть власник і редактор, бачать усі учасники.</summary>
public static class ZoneEndpoints
{
    public const int NameMaxLength = 60;

    public static void MapZoneEndpoints(this RouteGroupBuilder api)
    {
        var location = api.MapGroup("/locations/{locationId:guid}").WithTags("Locations");
        location.MapPost("/zones", Create);
        location.MapPatch("/zones/{zoneId:guid}", Update);
        location.MapDelete("/zones/{zoneId:guid}", Delete);
        location.MapPut("/zones/order", Reorder);
        location.MapGet("/zone-groups", ListGroups);
        location.MapPost("/zone-groups", CreateGroup);
        location.MapPatch("/zone-groups/{groupId:guid}", UpdateGroup);
        location.MapDelete("/zone-groups/{groupId:guid}", DeleteGroup);
    }

    private static async Task<IResult> Create(Guid locationId, ZoneRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var zone = db.Zones.Add(new Zone
        {
            LocationId = locationId,
            Name = LocationAccess.Name(request.Name, NameMaxLength),
            Icon = request.Icon is null ? null : LocationAccess.Optional(request.Icon, 40, "icon"),
            SortOrder = (await db.Zones.Where(z => z.LocationId == locationId).MaxAsync(z => (int?)z.SortOrder, ct) ?? -1) + 1,
        }).Entity;
        await db.SaveChangesAsync(ct);
        return Results.Created($"/locations/{locationId}/zones/{zone.Id}", new ZoneResponse(zone.Id, zone.Name, zone.Icon, zone.SortOrder));
    }

    private static async Task<ZoneResponse> Update(Guid locationId, Guid zoneId, ZoneRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var zone = await FindZone(db, locationId, zoneId, ct);
        if (request.Name is not null)
        {
            zone.Name = LocationAccess.Name(request.Name, NameMaxLength);
        }

        if (request.Icon is not null)
        {
            zone.Icon = LocationAccess.Optional(request.Icon, 40, "icon");
        }

        await db.SaveChangesAsync(ct);
        return new ZoneResponse(zone.Id, zone.Name, zone.Icon, zone.SortOrder);
    }

    /// <summary>Кімната зникає й з груп зон. Справи цієї кімнати переходять на всю локацію (задача 2.4).</summary>
    private static async Task<IResult> Delete(Guid locationId, Guid zoneId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var zone = await db.Zones.Include(z => z.Groups).SingleOrDefaultAsync(z => z.Id == zoneId && z.LocationId == locationId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "zone_not_found");
        zone.Groups.Clear();
        db.Zones.Remove(zone);

        // Справи без жодної кімнати переходять на всю локацію.
        var tasks = await db.Tasks.Include(t => t.Zones).Where(t => t.Zones.Any(z => z.ZoneId == zoneId)).ToListAsync(ct);
        foreach (var task in tasks)
        {
            task.Zones.RemoveAll(z => z.ZoneId == zoneId);
            if (task.Zones.Count == 0)
            {
                (task.ZoneScope, task.PerZoneCompletion) = (ZoneScope.Location, false);
            }
        }

        await db.Users.Where(u => u.ActiveZoneId == zoneId).ExecuteUpdateAsync(s => s.SetProperty(u => u.ActiveZoneId, (Guid?)null), ct);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary><c>ids</c> — усі кімнати локації в потрібному порядку.</summary>
    private static async Task<IResult> Reorder(Guid locationId, OrderRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var zones = await db.Zones.Where(z => z.LocationId == locationId).ToListAsync(ct);
        if (request.Ids is not { } ids || ids.Distinct().Count() != ids.Count || !zones.Select(z => z.Id).ToHashSet().SetEquals(ids))
        {
            throw LocationAccess.Invalid("ids", "must_list_all_zones");
        }

        foreach (var zone in zones)
        {
            zone.SortOrder = ids.ToList().IndexOf(zone.Id);
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<List<ZoneGroupResponse>> ListGroups(Guid locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Viewer, ct);
        var all = await ZoneIds(db, locationId, ct);
        var groups = await db.ZoneGroups.Include(g => g.Zones).Where(g => g.LocationId == locationId)
            .OrderByDescending(g => g.IncludesAll).ThenBy(g => g.CreatedAt).ToListAsync(ct);
        return groups.Select(g => ZoneGroupResponse.From(g, all)).ToList();
    }

    private static async Task<IResult> CreateGroup(Guid locationId, ZoneGroupRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var group = new ZoneGroup
        {
            LocationId = locationId,
            Name = LocationAccess.Name(request.Name, NameMaxLength),
            IncludesAll = request.IncludesAll ?? false,
            CreatedBy = me.UserId!.Value,
        };
        await SetZonesAsync(db, group, request.ZoneIds ?? [], ct);
        db.ZoneGroups.Add(group);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/locations/{locationId}/zone-groups/{group.Id}", ZoneGroupResponse.From(group, await ZoneIds(db, locationId, ct)));
    }

    private static async Task<ZoneGroupResponse> UpdateGroup(
        Guid locationId, Guid groupId, ZoneGroupRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var group = await db.ZoneGroups.Include(g => g.Zones).SingleOrDefaultAsync(g => g.Id == groupId && g.LocationId == locationId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "zone_group_not_found");
        if (request.Name is not null)
        {
            group.Name = LocationAccess.Name(request.Name, NameMaxLength);
        }

        group.IncludesAll = request.IncludesAll ?? group.IncludesAll;
        if (request.ZoneIds is not null || group.IncludesAll)
        {
            await SetZonesAsync(db, group, request.ZoneIds ?? [], ct);
        }

        await db.SaveChangesAsync(ct);
        return ZoneGroupResponse.From(group, await ZoneIds(db, locationId, ct));
    }

    private static async Task<IResult> DeleteGroup(Guid locationId, Guid groupId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var group = await db.ZoneGroups.Include(g => g.Zones).SingleOrDefaultAsync(g => g.Id == groupId && g.LocationId == locationId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "zone_group_not_found");
        group.Zones.Clear();
        db.ZoneGroups.Remove(group);
        foreach (var task in await db.Tasks.Where(t => t.ZoneGroupId == groupId).ToListAsync(ct))
        {
            (task.ZoneScope, task.ZoneGroupId) = (ZoneScope.Location, null);
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>У групу потрапляють лише зони її локації; чужа або видалена зона — 422.</summary>
    private static async Task SetZonesAsync(ModeSyncDbContext db, ZoneGroup group, IReadOnlyList<Guid> zoneIds, CancellationToken ct)
    {
        group.Zones.Clear();
        if (group.IncludesAll)
        {
            return;
        }

        var ids = zoneIds.Distinct().ToList();
        var zones = await db.Zones.Where(z => z.LocationId == group.LocationId && ids.Contains(z.Id)).ToListAsync(ct);
        if (zones.Count != ids.Count)
        {
            throw LocationAccess.Invalid("zone_ids", "zone_not_in_location");
        }

        group.Zones.AddRange(zones);
    }

    private static Task<List<Guid>> ZoneIds(ModeSyncDbContext db, Guid locationId, CancellationToken ct) =>
        db.Zones.Where(z => z.LocationId == locationId).OrderBy(z => z.SortOrder).Select(z => z.Id).ToListAsync(ct);

    private static async Task<Zone> FindZone(ModeSyncDbContext db, Guid locationId, Guid zoneId, CancellationToken ct) =>
        await db.Zones.SingleOrDefaultAsync(z => z.Id == zoneId && z.LocationId == locationId, ct)
        ?? throw new AppException(ErrorKind.NotFound, "zone_not_found");
}
