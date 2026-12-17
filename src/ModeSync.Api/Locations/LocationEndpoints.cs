using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Locations;

public sealed record ZoneResponse(Guid Id, string Name, string? Icon, int SortOrder);

/// <summary>
/// Локація очима учасника: <c>color</c> та <c>icon</c> — особисті, якщо задані, інакше спільні.
/// </summary>
public sealed record LocationResponse(
    Guid Id,
    string Name,
    string? Address,
    string? RegionId,
    double? GeoLat,
    double? GeoLng,
    string? SettlementName,
    bool ShowWeather,
    string? Color,
    string? Icon,
    string? SharedColor,
    string? SharedIcon,
    LocationRole Role,
    HomeMode HomeMode,
    bool IsPinned,
    int SortOrder,
    bool GeoSuggest,
    IReadOnlyList<ZoneResponse> Zones,
    string TimeZone,
    PowerState PowerState,
    string? PowerGroup,
    AlertState AlertState,
    bool PowerScheduleUnavailable = false)
{
    public static LocationResponse From(LocationMember m, IEnumerable<Zone> zones) => new(
        m.Location.Id, m.Location.Name, m.Location.Address, m.Location.RegionId, m.Location.GeoLat, m.Location.GeoLng,
        m.Location.SettlementName, m.Location.ShowWeather, m.Color ?? m.Location.Color, m.Icon ?? m.Location.Icon,
        m.Location.Color, m.Location.Icon, m.Role, m.HomeMode, m.IsPinned, m.SortOrder, m.GeoSuggest,
        zones.OrderBy(z => z.SortOrder).ThenBy(z => z.CreatedAt).Select(z => new ZoneResponse(z.Id, z.Name, z.Icon, z.SortOrder)).ToList(),
        m.Location.TimeZone,
        m.Location.CurrentPowerState,
        m.Location.PowerGroup,
        m.Location.CurrentAlertState,
        m.Location.PowerScheduleUnavailable);
}

public sealed record CreateLocationRequest(
    string? Name,
    LocationTemplate Template = LocationTemplate.Empty,
    string? Address = null,
    string? RegionId = null,
    double? GeoLat = null,
    double? GeoLng = null,
    string? SettlementName = null,
    bool ShowWeather = true,
    string? Color = null,
    string? Icon = null,
    string? TimeZone = null);

/// <summary>Змінюються лише передані поля; порожній рядок прибирає необов'язкове поле.</summary>
public sealed record UpdateLocationRequest(
    string? Name = null,
    string? Address = null,
    string? RegionId = null,
    double? GeoLat = null,
    double? GeoLng = null,
    string? SettlementName = null,
    bool? ShowWeather = null,
    string? Color = null,
    string? Icon = null,
    string? TimeZone = null);

/// <summary>Особисте для учасника; порожній <c>color</c>/<c>icon</c> повертає спільні.</summary>
public sealed record MySettingsRequest(
    HomeMode? HomeMode = null,
    bool? IsPinned = null,
    int? SortOrder = null,
    string? Color = null,
    string? Icon = null,
    bool? GeoSuggest = null);

public sealed record OrderRequest(IReadOnlyList<Guid>? Ids);

public static class LocationEndpoints
{
    public const int NameMaxLength = 80;

    public static void MapLocationEndpoints(this RouteGroupBuilder api)
    {
        var locations = api.MapGroup("/locations").WithTags("Locations");
        locations.MapGet("/", List);
        locations.MapPost("/", Create);
        locations.MapPut("/order", Reorder);
        locations.MapGet("/{id:guid}", Get);
        locations.MapPatch("/{id:guid}", Update);
        locations.MapDelete("/{id:guid}", Delete);
        locations.MapPatch("/{id:guid}/my-settings", UpdateMySettings);
    }

    /// <summary>Мої локації: закріплені вгорі, далі за моїм порядком.</summary>
    private static async Task<List<LocationResponse>> List(ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var members = await db.LocationMembers.Include(m => m.Location).ThenInclude(l => l.Zones)
            .Where(m => m.UserId == me.UserId)
            .OrderByDescending(m => m.IsPinned).ThenBy(m => m.SortOrder).ThenBy(m => m.JoinedAt)
            .ToListAsync(ct);
        return members.Select(m => LocationResponse.From(m, m.Location.Zones)).ToList();
    }

    private static async Task<LocationResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var member = await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        return LocationResponse.From(member, await db.Zones.Where(z => z.LocationId == id).ToListAsync(ct));
    }

    /// <summary>Нова локація одним запитом: творець стає власником, кімнати — з шаблону, плюс група «Всюди».</summary>
    private static async Task<IResult> Create(CreateLocationRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var location = new Location { Name = LocationAccess.Name(request.Name, NameMaxLength) };
        Apply(location, new UpdateLocationRequest(
            null, request.Address, request.RegionId, request.GeoLat, request.GeoLng, request.SettlementName, request.ShowWeather, request.Color, request.Icon,
            request.TimeZone ?? await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Timezone).SingleAsync(ct)));
        db.Locations.Add(location);

        var userId = me.UserId!.Value;
        var language = me.Language ?? "uk";
        var lastOrder = await db.LocationMembers.Where(m => m.UserId == userId).MaxAsync(m => (int?)m.SortOrder, ct) ?? -1;
        var member = db.LocationMembers.Add(new LocationMember
        {
            Location = location,
            UserId = userId,
            Role = LocationRole.Owner,
            JoinedAt = time.GetUtcNow(),
            SortOrder = lastOrder + 1,
        }).Entity;

        var order = 0;
        foreach (var room in LocationTemplates.RoomNames(request.Template, language))
        {
            location.Zones.Add(new Zone { Name = room, SortOrder = order++ });
        }

        db.ZoneGroups.Add(new ZoneGroup
        {
            LocationId = location.Id,
            Name = LocationTemplates.EverywhereGroupName(language),
            IncludesAll = true,
            CreatedBy = userId,
        });

        // Перша локація стає поточною.
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        user.ActiveLocationId ??= location.Id;

        await db.SaveChangesAsync(ct);
        return Results.Created($"/locations/{location.Id}", LocationResponse.From(member, location.Zones));
    }

    private static async Task<LocationResponse> Update(Guid id, UpdateLocationRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var member = await LocationAccess.RequireAsync(db, me, id, LocationRole.Editor, ct);
        Apply(member.Location, request);
        await db.SaveChangesAsync(ct);
        return LocationResponse.From(member, await db.Zones.Where(z => z.LocationId == id).ToListAsync(ct));
    }

    /// <summary>Лише власник. М'яке видалення локації та членства; дані лишаються для відновлення.</summary>
    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var member = await LocationAccess.RequireAsync(db, me, id, LocationRole.Owner, ct);
        db.Locations.Remove(member.Location);
        db.LocationMembers.RemoveRange(await db.LocationMembers.Where(m => m.LocationId == id).ToListAsync(ct));
        await db.Users.Where(u => u.ActiveLocationId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ActiveLocationId, (Guid?)null).SetProperty(u => u.ActiveZoneId, (Guid?)null), ct);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<LocationResponse> UpdateMySettings(Guid id, MySettingsRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var member = await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        member.HomeMode = request.HomeMode ?? member.HomeMode;
        member.IsPinned = request.IsPinned ?? member.IsPinned;
        member.SortOrder = request.SortOrder ?? member.SortOrder;
        member.GeoSuggest = request.GeoSuggest ?? member.GeoSuggest;
        if (request.Color is not null)
        {
            member.Color = LocationAccess.Color(request.Color);
        }

        if (request.Icon is not null)
        {
            member.Icon = LocationAccess.Optional(request.Icon, 40, "icon");
        }

        await db.SaveChangesAsync(ct);
        return LocationResponse.From(member, await db.Zones.Where(z => z.LocationId == id).ToListAsync(ct));
    }

    /// <summary>Мій порядок карток і чипів: <c>ids</c> — усі мої локації в потрібному порядку.</summary>
    private static async Task<IResult> Reorder(OrderRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var members = await db.LocationMembers.Where(m => m.UserId == me.UserId).ToListAsync(ct);
        if (request.Ids is not { } ids || ids.Distinct().Count() != ids.Count || !members.Select(m => m.LocationId).ToHashSet().SetEquals(ids))
        {
            throw LocationAccess.Invalid("ids", "must_list_all_my_locations");
        }

        foreach (var member in members)
        {
            member.SortOrder = ids.ToList().IndexOf(member.LocationId);
        }

        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static void Apply(Location location, UpdateLocationRequest request)
    {
        if (request.TimeZone is not null)
        {
            location.TimeZone = TimeZoneInfo.TryFindSystemTimeZoneById(request.TimeZone, out var zone) && zone.HasIanaId
                ? request.TimeZone
                : throw LocationAccess.Invalid("time_zone", "unknown_iana_timezone");
        }

        if (request.Name is not null)
        {
            location.Name = LocationAccess.Name(request.Name, NameMaxLength);
        }

        if (request.Address is not null)
        {
            location.Address = LocationAccess.Optional(request.Address, 200, "address");
        }

        if (request.RegionId is not null)
        {
            location.RegionId = request.RegionId.Length == 0 ? null
                : AirAlertRules.Uid(request.RegionId) is { } uid && uid.ToString(CultureInfo.InvariantCulture) == request.RegionId ? request.RegionId
                : throw LocationAccess.Invalid("region_id", "alerts_in_ua_uid");
        }

        if (request.SettlementName is not null)
        {
            location.SettlementName = LocationAccess.Optional(request.SettlementName, 100, "settlement_name");
        }

        if (request.GeoLat is { } lat)
        {
            location.GeoLat = lat is >= -90 and <= 90 ? lat : throw LocationAccess.Invalid("geo_lat", "range:-90..90");
        }

        if (request.GeoLng is { } lng)
        {
            location.GeoLng = lng is >= -180 and <= 180 ? lng : throw LocationAccess.Invalid("geo_lng", "range:-180..180");
        }

        location.ShowWeather = request.ShowWeather ?? location.ShowWeather;
        if (request.Color is not null)
        {
            location.Color = LocationAccess.Color(request.Color);
        }

        if (request.Icon is not null)
        {
            location.Icon = LocationAccess.Optional(request.Icon, 40, "icon");
        }
    }
}
