using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Auth;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

public sealed record AdminUserResponse(Guid Id, string Email, string? DisplayName, SystemRole SystemRole, DateTimeOffset CreatedAt);

public sealed record SystemRoleRequest(SystemRole? Role, string? Reason);

public static class AdminUsers
{
    public static void MapAdminUsers(this RouteGroupBuilder admin)
    {
        var users = admin.MapGroup("/users").WithTags("Admin: users");
        users.MapGet("/", Search);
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
            .Select(u => new AdminUserResponse(u.Id, u.Email, u.DisplayName, u.SystemRole, u.CreatedAt))
            .ToListAsync(ct);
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
