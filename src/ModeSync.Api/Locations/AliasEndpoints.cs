using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Locations;

public sealed record AliasRequest(string? Alias, Guid? LocationId = null);

public sealed record AliasResponse(Guid TargetUserId, string? DisplayName, Guid? LocationId, string Alias);

/// <summary>
/// Мої псевдо учасників. Задати може будь-яка роль, але лише для людини зі спільної локації.
/// Псевдо ніколи не віддається іншим користувачам: усі запити фільтрують за <c>owner_user_id = я</c>.
/// </summary>
public static class AliasEndpoints
{
    public static void MapAliasEndpoints(this RouteGroupBuilder api)
    {
        var aliases = api.MapGroup("/me/aliases").WithTags("Member aliases");
        aliases.MapGet("/", List);
        aliases.MapPut("/{userId:guid}", Set);
        aliases.MapDelete("/{userId:guid}", Remove);
    }

    /// <summary>Мої псевдо для показу в локації: псевдо цієї локації → загальне.</summary>
    public static async Task<Dictionary<Guid, string>> ForLocationAsync(ModeSyncDbContext db, Guid? me, Guid locationId, CancellationToken ct)
    {
        var aliases = await db.MemberAliases.Where(a => a.OwnerUserId == me && (a.LocationId == locationId || a.LocationId == null)).ToListAsync(ct);
        return aliases.GroupBy(a => a.TargetUserId).ToDictionary(g => g.Key, g => g.OrderBy(a => a.LocationId is null).First().Alias);
    }

    private static async Task<List<AliasResponse>> List(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        await db.MemberAliases.Where(a => a.OwnerUserId == me.UserId)
            .Join(db.Users, a => a.TargetUserId, u => u.Id, (a, u) => new AliasResponse(a.TargetUserId, u.DisplayName, a.LocationId, a.Alias))
            .ToListAsync(ct);

    private static async Task<AliasResponse> Set(Guid userId, AliasRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var alias = LocationAccess.Optional(request.Alias ?? "", MemberAlias.MaxLength, "alias")
            ?? throw LocationAccess.Invalid("alias", "required");
        await RequireSharedAsync(db, me, userId, request.LocationId, ct);

        var existing = await db.MemberAliases.SingleOrDefaultAsync(
            a => a.OwnerUserId == me.UserId && a.TargetUserId == userId && a.LocationId == request.LocationId, ct);
        if (existing is null)
        {
            db.MemberAliases.Add(new MemberAlias { OwnerUserId = me.UserId!.Value, TargetUserId = userId, LocationId = request.LocationId, Alias = alias });
        }
        else
        {
            existing.Alias = alias;
        }

        await db.SaveChangesAsync(ct);
        var name = await db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).SingleAsync(ct);
        return new AliasResponse(userId, name, request.LocationId, alias);
    }

    private static async Task<IResult> Remove(Guid userId, [FromQuery(Name = "location_id")] Guid? locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var alias = await db.MemberAliases.SingleOrDefaultAsync(a => a.OwnerUserId == me.UserId && a.TargetUserId == userId && a.LocationId == locationId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "alias_not_found");
        db.MemberAliases.Remove(alias);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Людина має бути в моїй локації: у вказаній або хоча б в одній спільній.</summary>
    private static async Task RequireSharedAsync(ModeSyncDbContext db, CurrentUser me, Guid userId, Guid? locationId, CancellationToken ct)
    {
        if (locationId is { } id)
        {
            await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        }

        var shared = await db.LocationMembers.AnyAsync(
            m => m.UserId == userId && me.LocationIds.Contains(m.LocationId) && (locationId == null || m.LocationId == locationId), ct);
        if (userId == me.UserId || !shared)
        {
            throw new AppException(ErrorKind.NotFound, "member_not_found");
        }
    }
}
