using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Auth;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Sessions;

public sealed record SessionResponse(
    Guid Id,
    string Name,
    string DeviceName,
    string? CustomName,
    DeviceKind DeviceKind,
    ClientApp Client,
    string? OsName,
    string? OsVersion,
    string? IpCountry,
    string? IpCity,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastActiveAt,
    bool Online,
    bool Current);

public sealed record RenameSessionRequest(string? CustomName);

/// <summary>«Мої пристрої»: список активних сесій, перейменування й вихід.</summary>
public static class SessionEndpoints
{
    /// <summary>«Онлайн» — був запит за останні 2 хв (SSE додасться з realtime).</summary>
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(2);

    public static void MapSessionEndpoints(this RouteGroupBuilder api)
    {
        var sessions = api.MapGroup("/me/sessions").WithTags("Account");
        sessions.MapGet("/", List);
        sessions.MapPatch("/{id:guid}", Rename);
        sessions.MapDelete("/{id:guid}", Revoke);
        sessions.MapPost("/revoke-others", RevokeOthers);
    }

    private static async Task<List<SessionResponse>> List(ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var onlineSince = time.GetUtcNow() - OnlineWindow;
        return await db.UserSessions.Where(s => s.UserId == me.UserId && s.RevokedAt == null)
            .OrderByDescending(s => s.Id == me.SessionId).ThenByDescending(s => s.LastActiveAt)
            .Select(s => new SessionResponse(
                s.Id, s.CustomName ?? s.DeviceName, s.DeviceName, s.CustomName, s.DeviceKind, s.Client, s.OsName, s.OsVersion,
                s.IpCountry, s.IpCity, s.CreatedAt, s.LastActiveAt, s.LastActiveAt >= onlineSince, s.Id == me.SessionId))
            .ToListAsync(ct);
    }

    private static async Task<IResult> Rename(Guid id, RenameSessionRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(request.CustomName) ? null : request.CustomName.Trim();
        if (name?.Length > UserSession.CustomNameMaxLength)
        {
            throw new AppException(ErrorKind.Validation, "validation_failed",
                errors: new Dictionary<string, string[]> { ["custom_name"] = [$"max_length:{UserSession.CustomNameMaxLength}"] });
        }

        var session = await Find(db, me, id, ct);
        session.CustomName = name;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Вихід з пристрою: наступний запит з нього отримає 401, refresh-токен більше не діє.</summary>
    private static async Task<IResult> Revoke(Guid id, ModeSyncDbContext db, CurrentUser me, SecurityJournal journal, TimeProvider time, CancellationToken ct)
    {
        var session = await Find(db, me, id, ct);
        var now = time.GetUtcNow();
        session.RevokedAt = now;
        journal.Record(session.UserId, id == me.SessionId ? SecurityEventType.SignOut : SecurityEventType.SessionRevoked, session.Id,
            details: new { DeviceName = session.CustomName ?? session.DeviceName });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> RevokeOthers(ModeSyncDbContext db, CurrentUser me, SecurityJournal journal, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var count = await RevokeAllAsync(db, me.UserId!.Value, now, ct, except: me.SessionId);
        journal.Record(me.UserId!.Value, SecurityEventType.AllSessionsRevoked, me.SessionId, details: new { Count = count, KeptCurrent = true });
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Відкликає всі активні сесії користувача (крім <paramref name="except"/>): наступний запит з них отримає 401,
    /// refresh-токени не діють. Повертає кількість.
    /// </summary>
    public static Task<int> RevokeAllAsync(ModeSyncDbContext db, Guid userId, DateTimeOffset now, CancellationToken ct, Guid? except = null) =>
        db.UserSessions.Where(s => s.UserId == userId && s.RevokedAt == null && s.Id != except)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now), ct);

    private static async Task<UserSession> Find(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct) =>
        await db.UserSessions.SingleOrDefaultAsync(s => s.Id == id && s.UserId == me.UserId && s.RevokedAt == null, ct)
        ?? throw new AppException(ErrorKind.NotFound, "session_not_found");
}
