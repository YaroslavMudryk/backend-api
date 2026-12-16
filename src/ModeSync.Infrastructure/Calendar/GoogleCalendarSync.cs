using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Calendar;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Calendar;

/// <summary>
/// Одностороння синхронізація ModeSync → Google: створює, оновлює й видаляє події в обраному календарі для записів,
/// створених після згоди. Збій лишає запис несинхронізованим, і наступний запуск (щохвилини) повторить його.
/// </summary>
public sealed class GoogleCalendarSync(ModeSyncDbContext db, GoogleCalendarClient google, TokenCipher cipher, TimeProvider time)
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var users = await db.GoogleCalendarConnections.Where(c => !c.Paused && !c.NeedsReconnect).Select(c => c.UserId).ToListAsync(ct);
        var changed = 0;
        foreach (var userId in users)
        {
            changed += await SyncUserAsync(userId, ct);
        }

        return changed;
    }

    public async Task<int> SyncUserAsync(Guid userId, CancellationToken ct)
    {
        var c = await db.GoogleCalendarConnections.SingleAsync(x => x.UserId == userId, ct);
        var changed = 0;
        try
        {
            var token = await AccessTokenAsync(c, ct);
            var zone = LocalTime.Zone(await db.Users.Where(u => u.Id == userId).Select(u => u.Timezone).SingleAsync(ct));
            var wanted = await WantedAsync(c, ct);
            var links = await db.GoogleCalendarLinks.Where(l => l.UserId == userId).ToListAsync(ct);
            foreach (var link in links.Where(l => !wanted.ContainsKey((l.SourceType, l.SourceId)) || l.CalendarId != c.CalendarId))
            {
                await google.DeleteAsync(token, link.CalendarId, link.GoogleEventId, ct);
                db.GoogleCalendarLinks.Remove(link);
                await db.SaveChangesAsync(ct);
                changed++;
            }

            var current = links.Where(l => l.CalendarId == c.CalendarId).ToDictionary(l => (l.SourceType, l.SourceId));
            foreach (var ((type, id), (version, body)) in wanted)
            {
                var link = current.GetValueOrDefault((type, id));
                if (link?.SyncedVersion == version)
                {
                    continue;
                }

                var json = body(zone);
                if (link is null || !await google.UpdateAsync(token, c.CalendarId, link.GoogleEventId, json, ct))
                {
                    var eventId = await google.InsertAsync(token, c.CalendarId, json, ct);
                    if (link is null)
                    {
                        link = new GoogleCalendarLink { UserId = userId, SourceType = type, SourceId = id, CalendarId = c.CalendarId, GoogleEventId = eventId };
                        db.GoogleCalendarLinks.Add(link);
                    }

                    link.GoogleEventId = eventId;
                }

                link.SyncedVersion = version;
                await db.SaveChangesAsync(ct);
                changed++;
            }

            (c.LastSyncedAt, c.LastError) = (time.GetUtcNow(), null);
        }
        catch (GoogleAuthException)
        {
            (c.NeedsReconnect, c.LastError) = (true, "reconnect_required");
        }
        catch (Exception e) when (e is GoogleApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            c.LastError = e.Message;
        }

        await db.SaveChangesAsync(ct);
        return changed;
    }

    /// <summary>Усі події в Google, створені ModeSync для користувача, — видалити (відключення «видалити події»).</summary>
    public async Task RemoveAllAsync(GoogleCalendarConnection c, CancellationToken ct)
    {
        var token = await AccessTokenAsync(c, ct);
        foreach (var link in await db.GoogleCalendarLinks.Where(l => l.UserId == c.UserId).ToListAsync(ct))
        {
            await google.DeleteAsync(token, link.CalendarId, link.GoogleEventId, ct);
        }
    }

    public async Task<string> AccessTokenAsync(GoogleCalendarConnection c, CancellationToken ct)
    {
        if (c.AccessToken is not null && c.AccessTokenExpiresAt > time.GetUtcNow())
        {
            return cipher.Decrypt(c.AccessToken);
        }

        var fresh = await google.RefreshAsync(cipher.Decrypt(c.RefreshToken), ct);
        (c.AccessToken, c.AccessTokenExpiresAt) = (cipher.Encrypt(fresh.AccessToken), fresh.ExpiresAt);
        if (fresh.RefreshToken is { } rotated)
        {
            c.RefreshToken = cipher.Encrypt(rotated);
        }

        await db.SaveChangesAsync(ct);
        return fresh.AccessToken;
    }

    /// <summary>Що має бути в Google: версія запису й тіло події (за часовим поясом користувача).</summary>
    private async Task<Dictionary<(string, Guid), (long Version, Func<TimeZoneInfo, JsonObject> Body)>> WantedAsync(GoogleCalendarConnection c, CancellationToken ct)
    {
        var result = new Dictionary<(string, Guid), (long, Func<TimeZoneInfo, JsonObject>)>();
        var all = c.LocationIds.Count == 0;
        if (c.Types.Contains(GoogleCalendarConnection.Events))
        {
            var events = await db.Events.AsNoTracking()
                .Where(e => e.UserId == c.UserId && e.CreatedAt >= c.ConnectedAt && (all || e.LocationId == null || c.LocationIds.Contains(e.LocationId.Value)))
                .ToListAsync(ct);
            foreach (var e in events)
            {
                result[(GoogleCalendarConnection.Events, e.Id)] = (e.Version, zone => Event(e, zone));
            }
        }

        if (c.Types.Contains(GoogleCalendarConnection.Tasks))
        {
            var tasks = await db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking()
                .Where(t => t.DueAt != null && t.Status != TaskState.Done && t.CreatedAt >= c.ConnectedAt && (all || c.LocationIds.Contains(t.LocationId))
                    && db.TaskAssignees.Any(a => a.TaskId == t.Id && a.UserId == c.UserId))
                .ToListAsync(ct);
            foreach (var t in tasks)
            {
                result[(GoogleCalendarConnection.Tasks, t.Id)] = (t.Version, _ => Task(t));
            }
        }

        return result;
    }

    public static JsonObject Event(CalendarEvent e, TimeZoneInfo zone)
    {
        var json = Body(e.Id, e.Title, e.Description);
        if (e.AllDay)
        {
            var start = LocalTime.DateOf(e.StartsAt, zone);
            var end = e.EndsAt is { } until ? LocalTime.DateOf(until, zone).AddDays(1) : start.AddDays(1);
            (json["start"], json["end"]) = (Date(start), Date(end > start ? end : start.AddDays(1)));
        }
        else
        {
            (json["start"], json["end"]) = (DateTime(e.StartsAt, zone), DateTime(e.EndsAt ?? e.StartsAt.AddHours(1), zone));
        }

        if (e.RecurrenceRule is { } rule)
        {
            json["recurrence"] = new JsonArray(rule.StartsWith("RRULE:", StringComparison.Ordinal) ? rule : "RRULE:" + rule);
        }

        return json;
    }

    private static JsonObject Task(TaskItem t)
    {
        var json = Body(t.Id, t.Title, t.Description);
        (json["start"], json["end"]) = (DateTime(t.DueAt!.Value, TimeZoneInfo.Utc), DateTime(t.DueAt.Value.AddMinutes(30), TimeZoneInfo.Utc));
        return json;
    }

    private static JsonObject Body(Guid id, string title, string? description) => new()
    {
        ["summary"] = title,
        ["description"] = description,
        ["extendedProperties"] = new JsonObject { ["private"] = new JsonObject { ["modesync_id"] = id.ToString() } },
    };

    private static JsonObject Date(DateOnly d) => new() { ["date"] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };

    private static JsonObject DateTime(DateTimeOffset at, TimeZoneInfo zone) => new()
    {
        ["dateTime"] = at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        ["timeZone"] = zone.Id,
    };
}
