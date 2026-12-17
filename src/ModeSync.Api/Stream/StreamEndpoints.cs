using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Api.Stream;

/// <summary>
/// <c>GET /stream</c> — SSE-потік змін з локацій користувача. Токен — у <c>Authorization</c> (fetch-стрім) або
/// <c>?access_token=</c> (EventSource). Після обриву клієнт передає <c>Last-Event-ID</c> і отримує пропущене за 5 хв;
/// давніше — подія <c>resync</c>, і клієнт довантажує зміни через <c>/sync/changes</c>.
/// </summary>
public static class StreamEndpoints
{
    public const string Path = "/stream";

    public static void MapStreamEndpoints(this RouteGroupBuilder api) =>
        api.MapGet(Path, Stream).WithTags("Stream").ExcludeFromDescription();

    private static async Task Stream(
        HttpContext http, CurrentUser me, StreamHub hub, IConnectionMultiplexer redis, IOptions<StreamOptions> options, TimeProvider time, IServiceScopeFactory scopes)
    {
        var ct = http.RequestAborted;
        var o = options.Value;
        var userId = me.UserId!.Value;
        var sessionId = me.SessionId;
        var slots = $"sse:{userId}";
        var slot = Guid.CreateVersion7().ToString();
        if (!await TakeSlotAsync(redis, slots, slot, o, time))
        {
            http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await http.Response.WriteAsJsonAsync(new { error_code = "too_many_streams", status = 429 }, ct);
            return;
        }

        var connection = await hub.OpenAsync(userId, ct, sessionId);
        try
        {
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            await WriteAsync(http, $"retry: 3000\n\n", ct);

            var sent = await ReplayAsync(http, connection, hub, scopes, o, time, ct);
            var heartbeat = TimeSpan.FromSeconds(o.HeartbeatSeconds);
            while (!ct.IsCancellationRequested)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(heartbeat);
                try
                {
                    var change = await connection.Queue.Reader.ReadAsync(wait.Token);
                    if (change.Type is "notification" or StreamConnection.BannersType)
                    {
                        // Спливаюче сповіщення й банери: без id, щоб не зсувати Last-Event-ID журналу змін.
                        await WriteAsync(http, $"event: {change.Type}\ndata: {change.Changes?.ToJsonString(ChangeJournalInterceptor.Json)}\n\n", ct);
                    }
                    else if (change.Seq > sent)
                    {
                        await WriteAsync(http, Event(change), ct);
                        sent = change.Seq;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Тиша: heartbeat, продовжити слот і перевірити, що сесія ще жива.
                    if (!await AliveAsync(scopes, sessionId, userId, ct))
                    {
                        return;
                    }

                    await redis.GetDatabase().SortedSetAddAsync(slots, slot, time.GetUtcNow().ToUnixTimeSeconds());
                    await WriteAsync(http, ": ping\n\n", ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Клієнт закрив з'єднання.
        }
        finally
        {
            hub.Close(connection);
            await redis.GetDatabase().SortedSetRemoveAsync(slots, slot);
        }
    }

    /// <summary>До 5 з'єднань на користувача на всіх вузлах; слот, що не оновлювався 3 heartbeat-и, вважається мертвим.</summary>
    private static async Task<bool> TakeSlotAsync(IConnectionMultiplexer redis, string key, string slot, StreamOptions o, TimeProvider time)
    {
        var db = redis.GetDatabase();
        var now = time.GetUtcNow().ToUnixTimeSeconds();
        await db.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, now - (3 * o.HeartbeatSeconds));
        if (await db.SortedSetLengthAsync(key) >= o.MaxConnectionsPerUser)
        {
            return false;
        }

        await db.SortedSetAddAsync(key, slot, now);
        await db.KeyExpireAsync(key, TimeSpan.FromHours(1));
        return true;
    }

    /// <summary>Пропущене після <c>Last-Event-ID</c>; повертає останній надісланий seq.</summary>
    private static async Task<long> ReplayAsync(
        HttpContext http, StreamConnection connection, StreamHub hub, IServiceScopeFactory scopes, StreamOptions o, TimeProvider time, CancellationToken ct)
    {
        var header = http.Request.Headers["Last-Event-ID"].FirstOrDefault() ?? http.Request.Query["last_event_id"].FirstOrDefault();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        if (!long.TryParse(header, out var last))
        {
            // Нове з'єднання: лише живі події, що прийшли після реєстрації з'єднання.
            return 0;
        }

        var locations = connection.Locations.ToList();
        var since = time.GetUtcNow().AddMinutes(-o.ReplayMinutes);
        var mine = db.EntityChanges.Where(c => c.Seq > last && ((c.LocationId != null && locations.Contains(c.LocationId.Value)) || c.RelatedUserId == connection.UserId));
        if (await mine.AnyAsync(c => c.CreatedAt < since, ct))
        {
            await WriteAsync(http, $"event: resync\ndata: {{\"since\":{last}}}\n\n", ct);
            return last;
        }

        var sent = last;
        foreach (var change in await mine.OrderBy(c => c.Seq).ToListAsync(ct))
        {
            var message = ChangeMessage.From(change);
            if (!change.Restricted || await hub.VisibleAsync(connection.UserId, message, ct))
            {
                await WriteAsync(http, Event(message), ct);
            }

            sent = change.Seq;
        }

        // Живі події, що чекають у черзі, з seq не більшим за надісланий, відкидаються як дублікати.
        return sent;
    }

    private static async Task<bool> AliveAsync(IServiceScopeFactory scopes, Guid? sessionId, Guid userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        return await db.UserSessions.AnyAsync(s => s.Id == sessionId && s.RevokedAt == null, ct)
            && await db.Users.AnyAsync(u => u.Id == userId && u.Status != UserStatus.Blocked, ct);
    }

    private static string Event(ChangeMessage change) =>
        $"id: {change.Seq}\nevent: {change.Type}\ndata: {JsonSerializer.Serialize(change, ChangeJournalInterceptor.Json)}\n\n";

    private static async Task WriteAsync(HttpContext http, string text, CancellationToken ct)
    {
        await http.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(text), ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
