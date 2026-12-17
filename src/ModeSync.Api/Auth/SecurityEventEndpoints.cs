using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Auth;

/// <summary>
/// Подія журналу безпеки для самого користувача. Хто саме з адмінів діяв, не показуємо: лише <c>actor = ADMIN</c>.
/// </summary>
public sealed record SecurityEventResponse(
    Guid Id,
    SecurityEventType Type,
    SecurityActor Actor,
    Guid? SessionId,
    string? DeviceName,
    ClientApp? Client,
    string? OsName,
    bool CurrentSession,
    string? IpCountry,
    string? IpCity,
    JsonElement? Details,
    string? Reason,
    DateTimeOffset CreatedAt);

public sealed record SecurityEventsPage(IReadOnlyList<SecurityEventResponse> Items, Guid? NextCursor);

public static class SecurityEventEndpoints
{
    public const int DefaultLimit = 30;
    public const int MaxLimit = 100;

    public static void MapSecurityEventEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/me/security-events", List).WithTags("Account");

    /// <summary>Найновіші зверху. <c>cursor</c> — <c>next_cursor</c> попередньої сторінки (id впорядковані за часом, UUID v7).</summary>
    private static Task<SecurityEventsPage> List(ModeSyncDbContext db, CurrentUser me, Guid? cursor, int? limit, CancellationToken ct) =>
        PageAsync(db, me.UserId!.Value, me.SessionId, cursor, limit, ct);

    /// <summary>Сторінка журналу користувача; спільна для «Мого журналу безпеки» і картки користувача в адмінці.</summary>
    public static async Task<SecurityEventsPage> PageAsync(ModeSyncDbContext db, Guid userId, Guid? currentSessionId, Guid? cursor, int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var query = db.SecurityEvents.Where(e => e.UserId == userId);
        if (cursor is { } before)
        {
            query = query.Where(e => e.Id < before);
        }

        var rows = await query.OrderByDescending(e => e.Id).Take(take + 1)
            .Select(e => new
            {
                Event = e,
                Session = db.UserSessions.Where(s => s.Id == e.SessionId)
                    .Select(s => new { Name = s.CustomName ?? s.DeviceName, s.Client, s.OsName })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        var items = rows.Take(take).Select(r => new SecurityEventResponse(
            r.Event.Id,
            r.Event.Type,
            r.Event.Actor,
            r.Event.SessionId,
            r.Session?.Name,
            r.Session?.Client,
            r.Session?.OsName,
            currentSessionId is not null && r.Event.SessionId == currentSessionId,
            r.Event.IpCountry,
            r.Event.IpCity,
            r.Event.Details is null ? null : JsonElement.Parse(r.Event.Details),
            r.Event.Reason,
            r.Event.CreatedAt)).ToList();
        return new SecurityEventsPage(items, rows.Count > take ? items[^1].Id : null);
    }
}
