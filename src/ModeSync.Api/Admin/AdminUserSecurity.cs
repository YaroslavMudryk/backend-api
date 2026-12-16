using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ModeSync.Api.Auth;
using ModeSync.Api.Profile;
using ModeSync.Api.Sessions;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

public sealed record ReasonRequest(string? Reason);

/// <param name="Until">До коли; без дати — безстроково.</param>
public sealed record BlockRequest(string? Reason, DateTimeOffset? Until = null);

public sealed record RecoveryLinkRequest(string? Reason, string? Email = null);

/// <param name="Token">Показується лише тут; зберігається хеш. Клієнт складає з нього посилання.</param>
public sealed record RecoveryLinkResponse(Guid Id, string Token, DateTimeOffset ExpiresAt);

public sealed record AdminResetSettingsRequest(IReadOnlyList<SettingsGroup>? Groups, string? Reason);

public sealed record UserStatusResponse(Guid Id, UserStatus Status, string? BlockedReason, DateTimeOffset? BlockedUntil);

/// <summary>
/// Вкладка «Безпека» картки користувача. Кожна дія вимагає причини й пишеться і в журнал дій адміна,
/// і в журнал безпеки користувача (як «Адміністратор»).
/// </summary>
public static class AdminUserSecurity
{
    public static void MapAdminUserSecurity(this RouteGroupBuilder admin)
    {
        var users = admin.MapGroup("/users/{id:guid}").WithTags("Admin: users");
        users.MapPost("/block", Block);
        users.MapPost("/unblock", Unblock);
        users.MapPost("/sessions/revoke-all", RevokeAll);
        users.MapDelete("/sessions/{sessionId:guid}", RevokeSession);
        users.MapPost("/recovery-links", CreateRecoveryLink);
        users.MapDelete("/identities/{identityId:guid}", UnlinkIdentity);
        users.MapPost("/settings/reset", ResetSettings);
        admin.MapDelete("/recovery-links/{linkId:guid}", RevokeRecoveryLink).WithTags("Admin: users");
    }

    /// <summary>Блокування одразу завершує всі сесії. Себе й останнього активного адміна заблокувати не можна.</summary>
    private static async Task<UserStatusResponse> Block(Guid id, BlockRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        var now = c.Time.GetUtcNow();
        if (request.Until <= now)
        {
            throw Invalid("until", "must_be_in_future");
        }

        if (id == c.Me.UserId)
        {
            throw new AppException(ErrorKind.Conflict, "cannot_block_self");
        }

        // Як і зміна ролі: два адміни не можуть одночасно заблокувати один одного.
        await using var transaction = await c.Db.Database.BeginTransactionAsync(ct);
        await c.Db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('system_role'))", ct);
        var user = await FindUser(c.Db, id, ct);
        if (user.SystemRole == SystemRole.Admin
            && !await c.Db.Users.AnyAsync(u => u.Id != id && u.SystemRole == SystemRole.Admin && u.Status == UserStatus.Active, ct))
        {
            throw new AppException(ErrorKind.Conflict, "last_admin");
        }

        var before = Status(user);
        (user.Status, user.BlockedReason, user.BlockedUntil, user.BlockedBy) = (UserStatus.Blocked, reason, request.Until, c.Me.UserId);
        var revoked = await SessionEndpoints.RevokeAllAsync(c.Db, id, now, ct);
        c.Audit.Record("user.block", before, Status(user), reason, targetUserId: id);
        Admin(c, id, SecurityEventType.AccountBlocked, reason, new { request.Until, RevokedSessions = revoked });
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        await transaction.CommitAsync(ct);
        return Status(user);
    }

    private static async Task<UserStatusResponse> Unblock(Guid id, ReasonRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        var user = await FindUser(c.Db, id, ct);
        if (user.Status == UserStatus.Blocked)
        {
            var before = Status(user);
            (user.Status, user.BlockedReason, user.BlockedUntil, user.BlockedBy) = (UserStatus.Active, null, null, null);
            c.Audit.Record("user.unblock", before, Status(user), reason, targetUserId: id);
            Admin(c, id, SecurityEventType.AccountUnblocked, reason);
            await c.Db.SaveChangesAsync(ct);
            await c.Journal.NotifyAsync(ct);
        await c.Journal.NotifyAsync(ct);
        }

        return Status(user);
    }

    private static async Task<IResult> RevokeAll(Guid id, ReasonRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        await FindUser(c.Db, id, ct);
        var count = await SessionEndpoints.RevokeAllAsync(c.Db, id, c.Time.GetUtcNow(), ct);
        c.Audit.Record("user.sessions.revoke_all", null, new { Count = count }, reason, targetUserId: id);
        Admin(c, id, SecurityEventType.AllSessionsRevoked, reason, new { Count = count });
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RevokeSession(Guid id, Guid sessionId, [FromBody] ReasonRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        var session = await c.Db.UserSessions.SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == id && s.RevokedAt == null, ct)
            ?? throw new AppException(ErrorKind.NotFound, "session_not_found");
        session.RevokedAt = c.Time.GetUtcNow();
        c.Audit.Record("user.session.revoke", null, new { SessionId = sessionId }, reason, targetUserId: id);
        Admin(c, id, SecurityEventType.SessionRevoked, reason, new { DeviceName = session.CustomName ?? session.DeviceName }, sessionId);
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Одноразове посилання на 24 год. Токен повертається лише в цій відповіді.</summary>
    private static async Task<RecoveryLinkResponse> CreateRecoveryLink(Guid id, RecoveryLinkRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        await FindUser(c.Db, id, ct);
        var now = c.Time.GetUtcNow();
        var token = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var link = c.Db.AccountRecoveryLinks.Add(new AccountRecoveryLink
        {
            UserId = id,
            CreatedBy = c.Me.UserId!.Value,
            TokenHash = TokenIssuer.Hash(token),
            Reason = reason,
            SentToEmail = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            CreatedAt = now,
            ExpiresAt = now + AccountRecoveryLink.Lifetime,
        }).Entity;
        c.Audit.Record("user.recovery_link.create", null, new { LinkId = link.Id, link.ExpiresAt, link.SentToEmail }, reason, targetUserId: id);
        Admin(c, id, SecurityEventType.RecoveryLinkCreated, reason, new { link.ExpiresAt });
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        return new RecoveryLinkResponse(link.Id, token, link.ExpiresAt);
    }

    private static async Task<IResult> RevokeRecoveryLink(Guid linkId, [FromBody] ReasonRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        var link = await c.Db.AccountRecoveryLinks.SingleOrDefaultAsync(l => l.Id == linkId && l.UsedAt == null && l.RevokedAt == null, ct)
            ?? throw new AppException(ErrorKind.NotFound, "recovery_link_not_found");
        link.RevokedAt = c.Time.GetUtcNow();
        c.Audit.Record("user.recovery_link.revoke", null, new { LinkId = linkId }, reason, targetUserId: link.UserId);
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Можна, якщо лишається інший спосіб входу або є активне посилання відновлення.</summary>
    private static async Task<IResult> UnlinkIdentity(Guid id, Guid identityId, [FromBody] ReasonRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        var now = c.Time.GetUtcNow();
        var identities = await c.Db.UserIdentities.Where(i => i.UserId == id).ToListAsync(ct);
        var identity = identities.SingleOrDefault(i => i.Id == identityId) ?? throw new AppException(ErrorKind.NotFound, "identity_not_found");
        if (identities.Count == 1
            && !await c.Db.AccountRecoveryLinks.AnyAsync(l => l.UserId == id && l.UsedAt == null && l.RevokedAt == null && l.ExpiresAt > now, ct))
        {
            throw new AppException(ErrorKind.Conflict, "last_identity");
        }

        c.Db.UserIdentities.Remove(identity);
        c.Audit.Record("user.identity.unlink", new { identity.Provider, identity.Email }, null, reason, targetUserId: id);
        Admin(c, id, SecurityEventType.IdentityUnlinked, reason, new { identity.Provider, identity.Email });
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        return Results.NoContent();
    }

    private static async Task<ProfileResponse> ResetSettings(Guid id, AdminResetSettingsRequest request, [AsParameters] Context c, CancellationToken ct)
    {
        var reason = RequireReason(request.Reason);
        if (request.Groups is not { Count: > 0 } groups)
        {
            throw Invalid("groups", "required");
        }

        var user = await FindUser(c.Db, id, ct);
        UserSettings.Reset(user, groups);
        c.Audit.Record("user.settings.reset", null, new { Groups = groups.Distinct() }, reason, targetUserId: id);
        Admin(c, id, SecurityEventType.SettingsReset, reason, new { Groups = groups.Distinct() });
        await c.Db.SaveChangesAsync(ct);
        await c.Journal.NotifyAsync(ct);
        return ProfileResponse.From(user);
    }

    private static void Admin(Context c, Guid userId, SecurityEventType type, string reason, object? details = null, Guid? sessionId = null) =>
        c.Journal.Record(userId, type, sessionId, details, SecurityActor.Admin, c.Me.UserId, reason);

    private static UserStatusResponse Status(User u) => new(u.Id, u.Status, u.BlockedReason, u.BlockedUntil);

    private static async Task<User> FindUser(ModeSyncDbContext db, Guid id, CancellationToken ct) =>
        await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "user_not_found");

    private static string RequireReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? throw Invalid("reason", "required") : reason.Trim();

    private static AppException Invalid(string field, string error) =>
        new(ErrorKind.Validation, "validation_failed", errors: new Dictionary<string, string[]> { [field] = [error] });

    /// <summary>Спільні залежності всіх дій.</summary>
    internal sealed record Context(ModeSyncDbContext Db, IAuditLog Audit, SecurityJournal Journal, CurrentUser Me, TimeProvider Time);
}
