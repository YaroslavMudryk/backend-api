using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Auth;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

public sealed record AdminUserResponse(Guid Id, string Email, string? DisplayName, SystemRole SystemRole, DateTimeOffset CreatedAt, UserStatus Status = UserStatus.Active);

public sealed record SystemRoleRequest(SystemRole? Role, string? Reason);

public sealed record AdminUserLocation(Guid Id, string Name, LocationRole Role, DateTimeOffset JoinedAt, int Members);

/// <param name="Ip">IP лише за останні 30 днів (як і зберігається).</param>
/// <param name="HasPushToken">Чи є токен push; сам токен ніколи не повертається.</param>
public sealed record AdminUserSession(
    Guid Id, string DeviceName, ClientApp Client, string? OsName, string? Ip, string? IpCountry, string? IpCity, DateTimeOffset CreatedAt,
    DateTimeOffset LastActiveAt, DateTimeOffset? RevokedAt, bool HasPushToken);

public sealed record AdminUserIdentity(Guid Id, IdentityProvider Provider, string? Email, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt);

public sealed record AdminRecoveryLink(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt, DateTimeOffset? RevokedAt, string? SentToEmail);

/// <summary>Картка користувача: профіль, статус, локації з ролями, сесії, способи входу. Без токенів і секретів.</summary>
public sealed record AdminUserCard(
    Guid Id, string Email, string? DisplayName, string? Username, SystemRole SystemRole, UserStatus Status, string? BlockedReason, DateTimeOffset? BlockedUntil,
    string Language, string Timezone, DateTimeOffset CreatedAt, DateTimeOffset? LastActiveAt, bool GoogleCalendarConnected,
    IReadOnlyList<AdminUserLocation> Locations, IReadOnlyList<AdminUserSession> Sessions, IReadOnlyList<AdminUserIdentity> Identities,
    IReadOnlyList<AdminRecoveryLink> RecoveryLinks);

public static class AdminUsers
{
    public static void MapAdminUsers(this RouteGroupBuilder admin)
    {
        var users = admin.MapGroup("/users").WithTags("Admin: users");
        users.MapGet("/", Search);
        users.MapGet("/{id:guid}", Card);
        users.MapGet("/{id:guid}/security-events", (Guid id, Guid? cursor, int? limit, ModeSyncDbContext db, CancellationToken ct) =>
            SecurityEventEndpoints.PageAsync(db, id, null, cursor, limit, ct));
        users.MapPatch("/{id:guid}/system-role", ChangeSystemRole);
    }

    /// <summary>Пошук за email або ім'ям, найновіші першими.</summary>
    private static async Task<List<AdminUserResponse>> Search(
        string? q, [FromQuery(Name = "system_role")] string? systemRole, int? limit, ModeSyncDbContext db, CancellationToken ct)
    {
        var query = db.Users.AsQueryable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(u => EF.Functions.ILike(u.Email, pattern) || EF.Functions.ILike(u.DisplayName!, pattern));
        }

        if (systemRole is not null)
        {
            // Значення переліків в API — SNAKE_UPPER ("ADMIN"), як і в JSON.
            if (!Enum.TryParse<SystemRole>(systemRole.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var role))
            {
                throw new AppException(ErrorKind.Validation, "validation_failed", errors: new Dictionary<string, string[]> { ["system_role"] = ["invalid"] });
            }

            query = query.Where(u => u.SystemRole == role);
        }

        return await query.OrderByDescending(u => u.CreatedAt)
            .Take(Math.Clamp(limit ?? 50, 1, 100))
            .Select(u => new AdminUserResponse(u.Id, u.Email, u.DisplayName, u.SystemRole, u.CreatedAt, u.Status))
            .ToListAsync(ct);
    }

    private static async Task<AdminUserCard> Card(Guid id, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var u = await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "user_not_found");
        var ipSince = time.GetUtcNow().AddDays(-30);
        var locations = await db.LocationMembers.IgnoreQueryFilters().Where(m => m.UserId == id && m.DeletedAt == null && m.Location.DeletedAt == null)
            .OrderBy(m => m.JoinedAt)
            .Select(m => new AdminUserLocation(m.LocationId, m.Location.Name, m.Role, m.JoinedAt,
                db.LocationMembers.IgnoreQueryFilters().Count(x => x.LocationId == m.LocationId && x.DeletedAt == null)))
            .ToListAsync(ct);
        var sessions = await db.UserSessions.AsNoTracking().Where(s => s.UserId == id).OrderByDescending(s => s.LastActiveAt).Take(50).ToListAsync(ct);
        var withPush = (await db.DeviceTokens.Where(t => t.UserId == id).Select(t => t.SessionId).ToListAsync(ct)).ToHashSet();
        var identities = await db.UserIdentities.AsNoTracking().Where(i => i.UserId == id)
            .Select(i => new AdminUserIdentity(i.Id, i.Provider, i.Email, i.CreatedAt, i.LastUsedAt)).ToListAsync(ct);
        var links = await db.AccountRecoveryLinks.AsNoTracking().Where(l => l.UserId == id).OrderByDescending(l => l.CreatedAt).Take(10)
            .Select(l => new AdminRecoveryLink(l.Id, l.CreatedAt, l.ExpiresAt, l.UsedAt, l.RevokedAt, l.SentToEmail)).ToListAsync(ct);
        return new(
            u.Id, u.Email, u.DisplayName, u.Username, u.SystemRole, u.Status, u.BlockedReason, u.BlockedUntil, u.Language, u.Timezone, u.CreatedAt,
            sessions.Count == 0 ? null : sessions.Max(s => s.LastActiveAt),
            await db.GoogleCalendarConnections.AnyAsync(c => c.UserId == id, ct),
            locations,
            [.. sessions.Select(s => new AdminUserSession(
                s.Id, s.CustomName ?? s.DeviceName, s.Client, s.OsName, s.IpUpdatedAt >= ipSince ? s.Ip?.ToString() : null, s.IpCountry, s.IpCity,
                s.CreatedAt, s.LastActiveAt, s.RevokedAt, withPush.Contains(s.Id)))],
            identities,
            links);
    }

    /// <summary>Зміна системної ролі з обов'язковою причиною. Останнього адміна понизити не можна.</summary>
    private static async Task<AdminUserResponse> ChangeSystemRole(
        Guid id,
        SystemRoleRequest request,
        ModeSyncDbContext db,
        IAuditLog audit,
        CurrentUser currentUser,
        SecurityJournal journal,
        CancellationToken ct)
    {
        if (request.Role is not { } role || string.IsNullOrWhiteSpace(request.Reason))
        {
            var errors = new Dictionary<string, string[]>();
            if (request.Role is null)
            {
                errors["role"] = ["required"];
            }

            if (string.IsNullOrWhiteSpace(request.Reason))
            {
                errors["reason"] = ["required"];
            }

            throw new AppException(ErrorKind.Validation, "validation_failed", errors: errors);
        }

        // Зміни ролей ідуть по одній: два адміни не можуть одночасно зняти один одного й лишити систему без адміна.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('system_role'))", ct);

        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "user_not_found");
        if (user.SystemRole != role)
        {
            if (user.SystemRole == SystemRole.Admin && await db.Users.CountAsync(u => u.SystemRole == SystemRole.Admin, ct) == 1)
            {
                throw new AppException(ErrorKind.Conflict, "last_admin");
            }

            var before = new { SystemRole = user.SystemRole };
            user.SystemRole = role;
            audit.Record("user.system_role.update", before, new { SystemRole = role }, request.Reason, targetUserId: user.Id);
            journal.Record(user.Id, SecurityEventType.SystemRoleChanged,
                details: new { From = before.SystemRole, To = role }, actor: SecurityActor.Admin, actorId: currentUser.UserId, reason: request.Reason);
            await db.SaveChangesAsync(ct);
            await journal.NotifyAsync(ct);
        }

        await transaction.CommitAsync(ct);
        return new AdminUserResponse(user.Id, user.Email, user.DisplayName, user.SystemRole, user.CreatedAt);
    }
}
