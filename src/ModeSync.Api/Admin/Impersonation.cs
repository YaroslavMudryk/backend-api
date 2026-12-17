using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModeSync.Api.Auth;
using ModeSync.Application;
using ModeSync.Domain.Admin;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

public sealed record ImpersonateRequest(string? Reason, int? Minutes);

public sealed record ImpersonationStarted(Guid Id, string AccessToken, DateTimeOffset ExpiresAt);

public sealed record ImpersonationResponse(
    Guid Id, Guid AdminId, string? AdminName, Guid TargetUserId, string? TargetName, string Reason,
    DateTimeOffset StartedAt, DateTimeOffset ExpiresAt, DateTimeOffset? EndedAt, IReadOnlyList<string> ViewedSections);

/// <summary>
/// «Перегляд як користувач»: окремий access-токен (<c>sub</c> = користувач, <c>act</c> = адмін, <c>imp</c> = сесія перегляду),
/// без refresh-токена й сесії пристрою. Будь-який запит, крім читання, відхиляє <see cref="ReadOnlyGuard"/>.
/// </summary>
public static class Impersonation
{
    public static void MapAdminImpersonation(this RouteGroupBuilder admin)
    {
        admin.MapPost("/users/{id:guid}/impersonate", Start).WithTags("Admin: users");
        var group = admin.MapGroup("/impersonations").WithTags("Admin: users");
        group.MapGet("", List);
        group.MapPost("/{id:guid}/end", End);
    }

    /// <summary>
    /// Перед кінцевою точкою: зміни заборонені (<c>403 impersonation_read_only</c>), SSE не відкривається, а кожен відкритий
    /// розділ (шаблон маршруту) записується в сесію перегляду. Охоплює всі ендпоінти, зокрема нові.
    /// </summary>
    public static IApplicationBuilder UseImpersonationGuard(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        if (context.User.FindFirst(AuthSetup.ImpersonationClaim) is not { } claim)
        {
            await next(context);
            return;
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !HttpMethods.IsOptions(context.Request.Method)
            || context.Request.Path.StartsWithSegments(Stream.StreamEndpoints.Path, StringComparison.Ordinal))
        {
            throw new AppException(ErrorKind.Forbidden, "impersonation_read_only");
        }

        if (context.GetEndpoint() is RouteEndpoint { RoutePattern.RawText: { } pattern })
        {
            var section = "GET /" + pattern.TrimStart('/');
            var db = context.RequestServices.GetRequiredService<ModeSyncDbContext>();
            var id = Guid.Parse(claim.Value);
            await db.Database.ExecuteSqlAsync(
                $"UPDATE admin_impersonations SET viewed_sections = array_append(viewed_sections, {section}) WHERE id = {id} AND NOT ({section} = ANY(viewed_sections))",
                context.RequestAborted);
        }

        await next(context);
    });

    /// <summary>Перевірка токена перегляду: сесія жива; активність і IP користувача не чіпаємо.</summary>
    internal static async Task ValidateAsync(TokenValidatedContext context, Guid impersonationId)
    {
        var services = context.HttpContext.RequestServices;
        var db = services.GetRequiredService<ModeSyncDbContext>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var session = await db.AdminImpersonations.Where(i => i.Id == impersonationId && i.EndedAt == null && i.ExpiresAt > now)
            .Select(i => new
            {
                i.TargetUserId,
                db.Users.Single(u => u.Id == i.TargetUserId).Language,
                LocationIds = db.LocationMembers.Where(m => m.UserId == i.TargetUserId).Select(m => m.LocationId).ToList(),
            })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        if (session is null)
        {
            context.Fail("Impersonation ended");
            return;
        }

        var currentUser = services.GetRequiredService<CurrentUser>();
        currentUser.UserId = session.TargetUserId;
        currentUser.ImpersonationId = impersonationId;
        currentUser.Language = session.Language;
        currentUser.LocationIds = session.LocationIds;
    }

    private static async Task<ImpersonationStarted> Start(
        Guid id, ImpersonateRequest request, ModeSyncDbContext db, CurrentUser me, IAuditLog audit, TimeProvider time,
        SymmetricSecurityKey key, IOptions<AuthOptions> options, CancellationToken ct)
    {
        var minutes = request.Minutes ?? AdminImpersonation.DefaultMinutes;
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            errors["reason"] = ["required"];
        }

        if (minutes is < 1 or > AdminImpersonation.MaxMinutes)
        {
            errors["minutes"] = ["out_of_range"];
        }

        if (errors.Count > 0)
        {
            throw new AppException(ErrorKind.Validation, "validation_failed", errors: errors);
        }

        if (id == me.UserId)
        {
            throw new AppException(ErrorKind.Validation, "impersonation_self");
        }

        var user = await db.Users.Where(u => u.Id == id).Select(u => new { u.Id, u.Language }).SingleOrDefaultAsync(ct)
            ?? throw new AppException(ErrorKind.NotFound, "user_not_found");
        var now = time.GetUtcNow();
        var session = new AdminImpersonation
        {
            AdminId = me.UserId!.Value,
            TargetUserId = id,
            Reason = request.Reason!.Trim(),
            StartedAt = now,
            ExpiresAt = now.AddMinutes(minutes),
        };
        db.AdminImpersonations.Add(session);
        audit.Record("user.impersonation.start", null, new { session.Id, session.ExpiresAt }, session.Reason, targetUserId: id, targetRef: session.Id.ToString());
        await db.SaveChangesAsync(ct);

        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.Value.Jwt.Issuer,
            Audience = options.Value.Jwt.Issuer,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = session.ExpiresAt.UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = id.ToString(),
                [AuthSetup.ActorClaim] = new Dictionary<string, object> { ["sub"] = session.AdminId.ToString() },
                [AuthSetup.ImpersonationClaim] = session.Id.ToString(),
                [AuthSetup.SystemRoleClaim] = "USER",
                [AuthSetup.LanguageClaim] = user.Language,
            },
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
        return new ImpersonationStarted(session.Id, token, session.ExpiresAt);
    }

    /// <summary>Завершити перегляд; у журнал адміна йдуть відкриті розділи.</summary>
    private static async Task<IResult> End(Guid id, ModeSyncDbContext db, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var session = await db.AdminImpersonations.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "impersonation_not_found");
        if (session.EndedAt is null)
        {
            var now = time.GetUtcNow();
            session.EndedAt = now < session.ExpiresAt ? now : session.ExpiresAt;
            audit.Record("user.impersonation.end", null, new { session.Id, session.EndedAt, session.ViewedSections }, session.Reason,
                targetUserId: session.TargetUserId, targetRef: session.Id.ToString());
            await db.SaveChangesAsync(ct);
        }

        return Results.NoContent();
    }

    private static async Task<List<ImpersonationResponse>> List(
        ModeSyncDbContext db, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "user_id")] Guid? userId, int? limit, CancellationToken ct)
    {
        var query = db.AdminImpersonations.AsNoTracking();
        query = userId is null ? query : query.Where(i => i.TargetUserId == userId);
        return await query.OrderByDescending(i => i.StartedAt).Take(Math.Clamp(limit ?? 50, 1, 200))
            .Select(i => new ImpersonationResponse(
                i.Id, i.AdminId, db.Users.Where(u => u.Id == i.AdminId).Select(u => u.DisplayName ?? u.Email).Single(),
                i.TargetUserId, db.Users.Where(u => u.Id == i.TargetUserId).Select(u => u.DisplayName ?? u.Email).Single(),
                i.Reason, i.StartedAt, i.ExpiresAt, i.EndedAt, i.ViewedSections))
            .ToListAsync(ct);
    }
}
