using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

public sealed record AuditEntryResponse(
    Guid Id, Guid AdminId, string? AdminName, string Action, Guid? TargetUserId, string? TargetRef,
    JsonElement? Before, JsonElement? After, string? Reason, DateTimeOffset CreatedAt);

public sealed record AuditPage(IReadOnlyList<AuditEntryResponse> Items, Guid? NextCursor);

public static class AdminAudit
{
    public static void MapAdminAudit(this RouteGroupBuilder admin) => admin.MapGet("/audit-log", List).WithTags("Admin");

    /// <summary>Журнал дій адмінів, новіші зверху. <c>action</c> — точна дія або префікс з <c>*</c> (<c>banner.*</c>).</summary>
    private static async Task<AuditPage> List(
        [FromQuery(Name = "admin_id")] Guid? adminId, [FromQuery(Name = "user_id")] Guid? userId, string? action,
        DateTimeOffset? from, DateTimeOffset? to, Guid? cursor, int? limit, ModeSyncDbContext db, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.AdminAuditLogs.AsNoTracking();
        query = adminId is null ? query : query.Where(a => a.AdminId == adminId);
        query = userId is null ? query : query.Where(a => a.TargetUserId == userId);
        query = action switch
        {
            null => query,
            _ when action.EndsWith('*') => query.Where(a => a.Action.StartsWith(action.TrimEnd('*'))),
            _ => query.Where(a => a.Action == action),
        };
        query = from is null ? query : query.Where(a => a.CreatedAt >= from);
        query = to is null ? query : query.Where(a => a.CreatedAt < to);
        query = cursor is null ? query : query.Where(a => a.Id < cursor);
        var rows = await query.OrderByDescending(a => a.Id).Take(take + 1)
            .Select(a => new { Entry = a, Name = db.Users.Where(u => u.Id == a.AdminId).Select(u => u.DisplayName ?? u.Email).FirstOrDefault() })
            .ToListAsync(ct);
        var items = rows.Take(take).Select(r => new AuditEntryResponse(
            r.Entry.Id, r.Entry.AdminId, r.Name, r.Entry.Action, r.Entry.TargetUserId, r.Entry.TargetRef,
            r.Entry.Before is null ? null : JsonElement.Parse(r.Entry.Before), r.Entry.After is null ? null : JsonElement.Parse(r.Entry.After),
            r.Entry.Reason, r.Entry.CreatedAt)).ToList();
        return new(items, rows.Count > take ? items[^1].Id : null);
    }
}
