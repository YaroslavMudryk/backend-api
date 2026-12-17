using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Locations;

/// <param name="Alias">Моє псевдо для цієї людини (бачу лише я); справжнє ім'я — <c>display_name</c>.</param>
public sealed record MemberResponse(Guid UserId, string? DisplayName, string? Alias, string? Username, string? AvatarUrl, LocationRole Role, DateTimeOffset JoinedAt);

public sealed record RoleRequest(LocationRole? Role);

public sealed record TransferOwnershipRequest(Guid? UserId);

/// <summary>
/// Учасники локації. Бачать усі; ролі змінює й власність передає лише власник; прибирати учасників можуть власник
/// і редактор (редактор — лише нижчих за себе). Локація ніколи не лишається без власника.
/// </summary>
public static class MemberEndpoints
{
    public static void MapMemberEndpoints(this RouteGroupBuilder api)
    {
        var members = api.MapGroup("/locations/{locationId:guid}").WithTags("Location members");
        members.MapGet("/members", List);
        members.MapPatch("/members/{userId:guid}", ChangeRole);
        members.MapDelete("/members/{userId:guid}", Remove);
        members.MapPost("/transfer-ownership", TransferOwnership);
    }

    private static async Task<List<MemberResponse>> List(Guid locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Viewer, ct);
        var members = await db.LocationMembers.Where(m => m.LocationId == locationId)
            .Join(db.Users, m => m.UserId, u => u.Id, (m, u) => new MemberResponse(u.Id, u.DisplayName, null, u.Username, u.AvatarUrl, m.Role, m.JoinedAt))
            .ToListAsync(ct);
        var aliases = await AliasEndpoints.ForLocationAsync(db, me.UserId, locationId, ct);

        // Ролі в БД — рядки, тож упорядковуємо за значенням переліку вже в пам'яті: власник першим.
        return members.Select(m => m with { Alias = aliases.GetValueOrDefault(m.UserId) })
            .OrderByDescending(m => m.Role).ThenBy(m => m.JoinedAt).ToList();
    }

    /// <summary>Лише власник; роль <c>OWNER</c> видається тільки передачею власності.</summary>
    private static async Task<MemberResponse> ChangeRole(Guid locationId, Guid userId, RoleRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Owner, ct);
        if (request.Role is not { } role || role == LocationRole.Owner)
        {
            throw LocationAccess.Invalid("role", request.Role is null ? "required" : "use_transfer_ownership");
        }

        var member = await FindAsync(db, locationId, userId, ct);
        if (member.Role == LocationRole.Owner)
        {
            throw new AppException(ErrorKind.Conflict, "owner_must_transfer");
        }

        var changed = member.Role != role;
        member.Role = role;
        await db.SaveChangesAsync(ct);
        if (changed)
        {
            var location = await db.Locations.Where(l => l.Id == locationId).Select(l => l.Name).SingleAsync(ct);
            await ModuleNotifications.SendAsync(db, new NotificationDraft("sharing.role_changed", "@notify.sharing_role_changed", $"@notify.role_{role.ToString().ToLowerInvariant()}", "location", locationId,
                Args: [location]), [userId], locationId, me.UserId, time.GetUtcNow(), ct);
        }
        return (await List(locationId, db, me, ct)).Single(m => m.UserId == userId);
    }

    /// <summary>Вихід (сам себе) або видалення учасника. Власник спершу передає права.</summary>
    private static async Task<IResult> Remove(Guid locationId, Guid userId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var self = userId == me.UserId;
        var actor = await LocationAccess.RequireAsync(db, me, locationId, self ? LocationRole.Viewer : LocationRole.Editor, ct);
        var member = self ? actor : await FindAsync(db, locationId, userId, ct);
        if (member.Role == LocationRole.Owner)
        {
            throw new AppException(ErrorKind.Conflict, "owner_must_transfer");
        }

        if (!self && actor.Role != LocationRole.Owner && member.Role >= actor.Role)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        db.LocationMembers.Remove(member);
        await db.Users.Where(u => u.Id == userId && u.ActiveLocationId == locationId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ActiveLocationId, (Guid?)null).SetProperty(u => u.ActiveZoneId, (Guid?)null), ct);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Власник передає права іншому учаснику й сам стає редактором.</summary>
    private static async Task<List<MemberResponse>> TransferOwnership(
        Guid locationId, TransferOwnershipRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var owner = await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Owner, ct);
        if (request.UserId is not { } userId || userId == me.UserId)
        {
            throw LocationAccess.Invalid("user_id", request.UserId is null ? "required" : "must_be_another_member");
        }

        var next = await FindAsync(db, locationId, userId, ct);
        (next.Role, owner.Role) = (LocationRole.Owner, LocationRole.Editor);
        await db.SaveChangesAsync(ct);
        return await List(locationId, db, me, ct);
    }

    private static async Task<LocationMember> FindAsync(ModeSyncDbContext db, Guid locationId, Guid userId, CancellationToken ct) =>
        await db.LocationMembers.SingleOrDefaultAsync(m => m.LocationId == locationId && m.UserId == userId, ct)
        ?? throw new AppException(ErrorKind.NotFound, "member_not_found");
}
