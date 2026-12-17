using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Users;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Locations;

public sealed record InviteRequest(Guid? UserId, LocationRole? Role);

/// <param name="ExpiresInDays">1, 7 або 30.</param>
/// <param name="MaxUses">Для <c>EXTERNAL</c> 1…20 (обов'язково), для <c>EXISTING_USERS</c> 1…50 або без обмежень.</param>
/// <param name="RequiresApproval">Для <c>EXTERNAL</c> за замовчуванням увімкнено.</param>
public sealed record InviteLinkRequest(
    InviteLinkKind? Kind,
    LocationRole? Role,
    int ExpiresInDays = 7,
    int? MaxUses = null,
    bool? RequiresApproval = null,
    string? Note = null);

public sealed record InviteResponse(Guid Id, Guid LocationId, string LocationName, Guid InviteeUserId, string? InviteeName, string? InvitedByName,
    LocationRole Role, DateTimeOffset ExpiresAt);

public sealed record InviteLinkResponse(Guid Id, InviteLinkKind Kind, LocationRole Role, int? MaxUses, int UsesCount, bool RequiresApproval,
    string? Note, DateTimeOffset ExpiresAt);

/// <param name="Token">Показується лише тут; посилання — <c>/j/{token}</c>, він же код для QR.</param>
public sealed record CreatedInviteLinkResponse(Guid Id, string Token, InviteLinkKind Kind, LocationRole Role, int? MaxUses, bool RequiresApproval, DateTimeOffset ExpiresAt);

public sealed record LocationInvitesResponse(IReadOnlyList<InviteResponse> Invites, IReadOnlyList<InviteLinkResponse> Links);

/// <summary>Публічний перегляд посилання: без вмісту локації.</summary>
public sealed record JoinPreviewResponse(string LocationName, string? InvitedByName, LocationRole Role, InviteLinkKind Kind, bool RequiresApproval, DateTimeOffset ExpiresAt);

public enum JoinResult
{
    Joined,
    PendingApproval,
    AlreadyMember,
}

public sealed record JoinResponse(JoinResult Status, Guid LocationId);

public sealed record JoinRequestResponse(Guid Id, Guid UserId, string? DisplayName, string? Email, bool IsNewAccount, LocationRole Role, DateTimeOffset CreatedAt);

/// <summary>
/// Три способи запросити людину: персональне запрошення знайденого користувача, посилання для наявних акаунтів
/// і зовнішнє посилання з реєстрацією. Створюють і відкликають власник і редактор; роль — до редактора й не вища за свою.
/// </summary>
public static class InviteEndpoints
{
    private static readonly string[] LocationFilter = [ModeSyncDbContext.LocationFilter];

    public static void MapInviteEndpoints(this RouteGroupBuilder api)
    {
        var location = api.MapGroup("/locations/{locationId:guid}").WithTags("Location invites");
        location.MapGet("/invites", ListForLocation);
        location.MapPost("/invites", Invite).RequireRateLimiting("invites");
        location.MapDelete("/invites/{inviteId:guid}", RevokeInvite);
        location.MapPost("/invite-links", CreateLink).RequireRateLimiting("invites");
        location.MapDelete("/invite-links/{linkId:guid}", RevokeLink);
        location.MapGet("/join-requests", JoinRequests);
        location.MapPost("/join-requests/{useId:guid}/approve", (Guid locationId, Guid useId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            DecideAsync(locationId, useId, true, db, me, time, ct));
        location.MapPost("/join-requests/{useId:guid}/reject", (Guid locationId, Guid useId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            DecideAsync(locationId, useId, false, db, me, time, ct));

        var mine = api.MapGroup("/invites").WithTags("Location invites");
        mine.MapGet("/", ListMine);
        mine.MapPost("/{inviteId:guid}/accept", (Guid inviteId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            AnswerAsync(inviteId, true, db, me, time, ct));
        mine.MapPost("/{inviteId:guid}/decline", (Guid inviteId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            AnswerAsync(inviteId, false, db, me, time, ct));

        var join = api.MapGroup("/join").WithTags("Location invites");
        join.MapGet("/{token}", Preview).AllowAnonymous().RequireRateLimiting("invite_link");
        join.MapPost("/{token}", Join).RequireRateLimiting("invite_link");
    }

    private static async Task<IResult> Invite(Guid locationId, InviteRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var actor = await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var role = GrantableRole(request.Role, actor);
        if (request.UserId is not { } userId || !await db.Users.AnyAsync(u => u.Id == userId, ct))
        {
            throw LocationAccess.Invalid("user_id", request.UserId is null ? "required" : "user_not_found");
        }

        if (await db.LocationMembers.AnyAsync(m => m.LocationId == locationId && m.UserId == userId, ct))
        {
            throw new AppException(ErrorKind.Conflict, "already_member");
        }

        var now = time.GetUtcNow();
        if (await db.LocationInvites.AnyAsync(i => i.LocationId == locationId && i.InviteeUserId == userId && i.Status == InviteStatus.Pending && i.ExpiresAt > now, ct))
        {
            throw new AppException(ErrorKind.Conflict, "invite_exists");
        }

        var invite = db.LocationInvites.Add(new LocationInvite
        {
            LocationId = locationId,
            InvitedBy = me.UserId!.Value,
            InviteeUserId = userId,
            Role = role,
            ExpiresAt = now + LocationInvite.Lifetime,
        }).Entity;
        await db.SaveChangesAsync(ct);
        var location = await db.Locations.Where(l => l.Id == locationId).Select(l => l.Name).SingleAsync(ct);
        await ModuleNotifications.SendAsync(db, new NotificationDraft("sharing.invited", "@notify.sharing_invited", await ModuleNotifications.NameAsync(db, me.UserId, ct),
            "location_invite", invite.Id, Args: [location]), [userId], null, me.UserId, now, ct);
        return Results.Created($"/locations/{locationId}/invites/{invite.Id}", (await InvitesQuery(db, i => i.Id == invite.Id).SingleAsync(ct)));
    }

    private static async Task<IResult> CreateLink(Guid locationId, InviteLinkRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var actor = await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var role = GrantableRole(request.Role, actor);
        if (request.Kind is not { } kind)
        {
            throw LocationAccess.Invalid("kind", "required");
        }

        if (request.ExpiresInDays is not (1 or 7 or 30))
        {
            throw LocationAccess.Invalid("expires_in_days", "one_of:1,7,30");
        }

        var (min, max) = kind == InviteLinkKind.External ? (1, LocationInviteLink.MaxExternalUses) : (1, LocationInviteLink.MaxExistingUsersUses);
        if (request.MaxUses is { } uses ? uses < min || uses > max : kind == InviteLinkKind.External)
        {
            throw LocationAccess.Invalid("max_uses", $"range:{min}..{max}");
        }

        var token = InviteTokens.New();
        var link = db.LocationInviteLinks.Add(new LocationInviteLink
        {
            LocationId = locationId,
            CreatedBy = me.UserId!.Value,
            Kind = kind,
            TokenHash = InviteTokens.Hash(token),
            Role = role,
            MaxUses = request.MaxUses,
            RequiresApproval = request.RequiresApproval ?? kind == InviteLinkKind.External,
            Note = request.Note is null ? null : LocationAccess.Optional(request.Note, 100, "note"),
            ExpiresAt = time.GetUtcNow().AddDays(request.ExpiresInDays),
        }).Entity;
        await db.SaveChangesAsync(ct);
        return Results.Created($"/locations/{locationId}/invite-links/{link.Id}",
            new CreatedInviteLinkResponse(link.Id, token, link.Kind, link.Role, link.MaxUses, link.RequiresApproval, link.ExpiresAt));
    }

    /// <summary>Активні запрошення й посилання локації.</summary>
    private static async Task<LocationInvitesResponse> ListForLocation(Guid locationId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var now = time.GetUtcNow();
        var invites = await InvitesQuery(db, i => i.LocationId == locationId && i.Status == InviteStatus.Pending && i.ExpiresAt > now).ToListAsync(ct);
        var links = await db.LocationInviteLinks
            .Where(l => l.LocationId == locationId && l.RevokedAt == null && l.ExpiresAt > now && (l.MaxUses == null || l.UsesCount < l.MaxUses))
            .OrderByDescending(l => l.CreatedAt)
            .Select(l => new InviteLinkResponse(l.Id, l.Kind, l.Role, l.MaxUses, l.UsesCount, l.RequiresApproval, l.Note, l.ExpiresAt))
            .ToListAsync(ct);
        return new LocationInvitesResponse(invites, links);
    }

    private static async Task<IResult> RevokeInvite(Guid locationId, Guid inviteId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var invite = await db.LocationInvites.SingleOrDefaultAsync(i => i.Id == inviteId && i.LocationId == locationId && i.Status == InviteStatus.Pending, ct)
            ?? throw new AppException(ErrorKind.NotFound, "invite_not_found");
        invite.Status = InviteStatus.Revoked;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RevokeLink(Guid locationId, Guid linkId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var link = await db.LocationInviteLinks.SingleOrDefaultAsync(l => l.Id == linkId && l.LocationId == locationId && l.RevokedAt == null, ct)
            ?? throw new AppException(ErrorKind.NotFound, "invite_link_not_found");
        link.RevokedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Мої вхідні персональні запрошення (ще не в локації, тож повз фільтр локацій).</summary>
    private static async Task<List<InviteResponse>> ListMine(ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return await InvitesQuery(db, i => i.InviteeUserId == me.UserId && i.Status == InviteStatus.Pending && i.ExpiresAt > now
            && db.Locations.Any(l => l.Id == i.LocationId)).ToListAsync(ct);
    }

    private static async Task<IResult> AnswerAsync(Guid inviteId, bool accept, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var invite = await db.LocationInvites.IgnoreQueryFilters(LocationFilter)
            .SingleOrDefaultAsync(i => i.Id == inviteId && i.InviteeUserId == me.UserId && i.Status == InviteStatus.Pending && i.ExpiresAt > now
                && db.Locations.Any(l => l.Id == i.LocationId), ct)
            ?? throw new AppException(ErrorKind.NotFound, "invite_not_found");
        invite.Status = accept ? InviteStatus.Accepted : InviteStatus.Declined;
        if (accept)
        {
            await AddMemberAsync(db, invite.LocationId, me.UserId!.Value, invite.Role, now, ct);
        }

        await db.SaveChangesAsync(ct);
        if (accept)
        {
            await JoinedAsync(db, invite.LocationId, me.UserId!.Value, now, ct);
        }

        return accept ? Results.Ok(new JoinResponse(JoinResult.Joined, invite.LocationId)) : Results.NoContent();
    }

    private static async Task<JoinPreviewResponse> Preview(string token, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var link = await ActiveLinkAsync(db, token, time.GetUtcNow(), ct);
        var location = await db.Locations.SingleAsync(l => l.Id == link.LocationId, ct);
        var inviter = await db.Users.Where(u => u.Id == link.CreatedBy).Select(u => u.DisplayName).SingleAsync(ct);
        return new JoinPreviewResponse(location.Name, inviter, link.Role, link.Kind, link.RequiresApproval, link.ExpiresAt);
    }

    /// <summary>
    /// Приєднання за посиланням. «Новий акаунт» — створений після посилання: посилання для наявних акаунтів йому не підходить.
    /// З ручним підтвердженням людина потрапляє в «Очікують підтвердження».
    /// </summary>
    private static async Task<JoinResponse> Join(string token, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var link = await ActiveLinkAsync(db, token, now, ct);
        var userId = me.UserId!.Value;
        if (await db.LocationMembers.AnyAsync(m => m.LocationId == link.LocationId && m.UserId == userId, ct))
        {
            return new JoinResponse(JoinResult.AlreadyMember, link.LocationId);
        }

        var pending = await db.LocationInviteLinkUses.IgnoreQueryFilters(LocationFilter)
            .AnyAsync(u => u.LocationId == link.LocationId && u.UserId == userId && u.Status == InviteLinkUseStatus.PendingApproval, ct);
        if (pending)
        {
            return new JoinResponse(JoinResult.PendingApproval, link.LocationId);
        }

        var isNewAccount = await db.Users.Where(u => u.Id == userId).Select(u => u.CreatedAt).SingleAsync(ct) >= link.CreatedAt;
        if (isNewAccount && link.Kind == InviteLinkKind.ExistingUsers)
        {
            throw new AppException(ErrorKind.Forbidden, "invite_link_existing_users_only");
        }

        // Атомарно: останнє використання не дістанеться двом людям одночасно.
        var claimed = await db.LocationInviteLinks.IgnoreQueryFilters(LocationFilter)
            .Where(l => l.Id == link.Id && l.RevokedAt == null && l.ExpiresAt > now && (l.MaxUses == null || l.UsesCount < l.MaxUses))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.UsesCount, l => l.UsesCount + 1), ct);
        if (claimed == 0)
        {
            throw new AppException(ErrorKind.NotFound, "invite_link_invalid");
        }

        var status = link.RequiresApproval ? InviteLinkUseStatus.PendingApproval : InviteLinkUseStatus.Joined;
        db.LocationInviteLinkUses.Add(new LocationInviteLinkUse
        {
            LocationId = link.LocationId,
            LinkId = link.Id,
            UserId = userId,
            IsNewAccount = isNewAccount,
            Status = status,
        });
        if (status == InviteLinkUseStatus.Joined)
        {
            await AddMemberAsync(db, link.LocationId, userId, link.Role, now, ct);
        }

        await db.SaveChangesAsync(ct);
        if (status == InviteLinkUseStatus.Joined)
        {
            await JoinedAsync(db, link.LocationId, userId, now, ct);
        }

        return new JoinResponse(status == InviteLinkUseStatus.Joined ? JoinResult.Joined : JoinResult.PendingApproval, link.LocationId);
    }

    private static async Task<List<JoinRequestResponse>> JoinRequests(Guid locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var requests = await db.LocationInviteLinkUses.Where(u => u.LocationId == locationId && u.Status == InviteLinkUseStatus.PendingApproval)
            .OrderBy(x => x.CreatedAt)
            .Join(db.Users, x => x.UserId, u => u.Id, (x, u) => new JoinRequestResponse(x.Id, u.Id, u.DisplayName, u.Email, x.IsNewAccount, x.Link.Role, x.CreatedAt))
            .ToListAsync(ct);
        return requests.Select(r => r with { Email = UserSearchEndpoints.MaskEmail(r.Email!) }).ToList();
    }

    private static async Task<IResult> DecideAsync(Guid locationId, Guid useId, bool approve, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Editor, ct);
        var use = await db.LocationInviteLinkUses.Include(u => u.Link)
            .SingleOrDefaultAsync(u => u.Id == useId && u.LocationId == locationId && u.Status == InviteLinkUseStatus.PendingApproval, ct)
            ?? throw new AppException(ErrorKind.NotFound, "join_request_not_found");
        var now = time.GetUtcNow();
        (use.Status, use.DecidedBy, use.DecidedAt) = (approve ? InviteLinkUseStatus.Joined : InviteLinkUseStatus.Rejected, me.UserId, now);
        var joined = approve && !await db.LocationMembers.AnyAsync(m => m.LocationId == locationId && m.UserId == use.UserId, ct);
        if (joined)
        {
            await AddMemberAsync(db, locationId, use.UserId, use.Link.Role, now, ct);
        }

        await db.SaveChangesAsync(ct);
        if (joined)
        {
            await JoinedAsync(db, locationId, use.UserId, now, ct);
        }

        return Results.NoContent();
    }

    /// <summary>Через запрошення — щонайбільше редактор і не вище за роль того, хто запрошує.</summary>
    private static LocationRole GrantableRole(LocationRole? role, LocationMember actor) => role switch
    {
        null => throw LocationAccess.Invalid("role", "required"),
        LocationRole.Owner => throw LocationAccess.Invalid("role", "owner_not_grantable"),
        var r when r > actor.Role => throw new AppException(ErrorKind.Forbidden, "location_role_required"),
        var r => r.Value,
    };

    private static async Task<LocationInviteLink> ActiveLinkAsync(ModeSyncDbContext db, string token, DateTimeOffset now, CancellationToken ct)
    {
        var hash = InviteTokens.Hash(token);
        var link = await db.LocationInviteLinks.IgnoreQueryFilters(LocationFilter).SingleOrDefaultAsync(l => l.TokenHash == hash, ct);
        return link is not null && link.IsActive(now) && await db.Locations.AnyAsync(l => l.Id == link.LocationId, ct)
            ? link
            : throw new AppException(ErrorKind.NotFound, "invite_link_invalid");
    }

    /// <summary><c>sharing.member_joined</c> іншим учасникам локації.</summary>
    private static async Task JoinedAsync(ModeSyncDbContext db, Guid locationId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var location = await db.Locations.IgnoreQueryFilters(LocationFilter).Where(l => l.Id == locationId).Select(l => l.Name).SingleAsync(ct);
        var draft = new NotificationDraft("sharing.member_joined", "@notify.sharing_member_joined", null, "location", locationId,
            Args: [await ModuleNotifications.NameAsync(db, userId, ct) ?? "", location]);
        await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, locationId, ct), locationId, userId, now, ct);
    }

    private static async Task AddMemberAsync(ModeSyncDbContext db, Guid locationId, Guid userId, LocationRole role, DateTimeOffset now, CancellationToken ct)
    {
        var lastOrder = await db.LocationMembers.Where(m => m.UserId == userId).MaxAsync(m => (int?)m.SortOrder, ct) ?? -1;
        db.LocationMembers.Add(new LocationMember { LocationId = locationId, UserId = userId, Role = role, JoinedAt = now, SortOrder = lastOrder + 1 });
    }

    private static IQueryable<InviteResponse> InvitesQuery(ModeSyncDbContext db, System.Linq.Expressions.Expression<Func<LocationInvite, bool>> filter) =>
        db.LocationInvites.IgnoreQueryFilters(LocationFilter).Where(filter)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new InviteResponse(
                i.Id,
                i.LocationId,
                db.Locations.Where(l => l.Id == i.LocationId).Select(l => l.Name).Single(),
                i.InviteeUserId,
                db.Users.Where(u => u.Id == i.InviteeUserId).Select(u => u.DisplayName).Single(),
                db.Users.Where(u => u.Id == i.InvitedBy).Select(u => u.DisplayName).Single(),
                i.Role,
                i.ExpiresAt));
}
