using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Calendar;
using ModeSync.Infrastructure.Calendar;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Calendar;

/// <param name="Code">Код авторизації Google з дозволом <c>https://www.googleapis.com/auth/calendar.events</c> і <c>calendar.calendarlist.readonly</c>.</param>
/// <param name="RedirectUri">Той самий redirect_uri, що й під час отримання коду: «postmessage» для веб-popup, порожньо для serverAuthCode з мобільного.</param>
public sealed record GoogleConnectRequest(string? Code, string? RedirectUri);

public sealed record GoogleCalendarSettingsRequest(string? CalendarId, IReadOnlyList<string>? Types, IReadOnlyList<Guid>? LocationIds, bool? Paused);

public sealed record GoogleCalendarStatus(
    bool Connected, bool Available, string? CalendarId, IReadOnlyList<string> Types, IReadOnlyList<Guid> LocationIds, bool Paused,
    DateTimeOffset? ConnectedAt, DateTimeOffset? LastSyncedAt, string? LastError, bool NeedsReconnect);

/// <summary>Google Calendar: підключення за згодою, вибір календаря, типів і локацій, пауза, відключення.</summary>
public static class GoogleCalendarEndpoints
{
    public static void MapGoogleCalendarEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/me/google-calendar").WithTags("Calendar");
        group.MapGet("", Status);
        group.MapPost("/connect", Connect);
        group.MapGet("/calendars", Calendars);
        group.MapPatch("", Update);
        group.MapDelete("", Disconnect);
    }

    private static async Task<GoogleCalendarStatus> Status(ModeSyncDbContext db, CurrentUser me, IOptions<GoogleCalendarOptions> options, CancellationToken ct) =>
        From(await db.GoogleCalendarConnections.AsNoTracking().SingleOrDefaultAsync(c => c.UserId == me.UserId, ct), options.Value.Configured);

    /// <summary>Обмін коду на токени; синхронізуються лише записи, створені після цього моменту.</summary>
    private static async Task<GoogleCalendarStatus> Connect(
        GoogleConnectRequest r, ModeSyncDbContext db, CurrentUser me, GoogleCalendarClient google, TokenCipher cipher, IOptions<GoogleCalendarOptions> options,
        TimeProvider time, CancellationToken ct)
    {
        if (!options.Value.Configured)
        {
            throw new AppException(ErrorKind.Unavailable, "google_calendar_not_configured");
        }

        var code = string.IsNullOrWhiteSpace(r.Code) ? throw LocationAccess.Invalid("code", "required") : r.Code;
        // Код із мобільного (serverAuthCode) обмінюється без redirect_uri; веб-popup передає «postmessage».
        var redirect = r.RedirectUri ?? "";
        GoogleTokens tokens;
        try
        {
            tokens = await google.ExchangeCodeAsync(code, redirect, ct);
        }
        catch (Exception e) when (e is GoogleAuthException or GoogleApiException)
        {
            throw new AppException(ErrorKind.Validation, "google_code_invalid");
        }

        var refresh = tokens.RefreshToken ?? throw new AppException(ErrorKind.Validation, "google_offline_access_required");
        var userId = me.UserId!.Value;
        var connection = await db.GoogleCalendarConnections.SingleOrDefaultAsync(c => c.UserId == userId, ct);
        if (connection is null)
        {
            connection = new GoogleCalendarConnection { UserId = userId, RefreshToken = "", ConnectedAt = time.GetUtcNow() };
            db.GoogleCalendarConnections.Add(connection);
        }

        (connection.RefreshToken, connection.AccessToken, connection.AccessTokenExpiresAt) = (cipher.Encrypt(refresh), cipher.Encrypt(tokens.AccessToken), tokens.ExpiresAt);
        (connection.NeedsReconnect, connection.LastError) = (false, null);
        await db.SaveChangesAsync(ct);
        return From(connection, true);
    }

    private static async Task<List<GoogleCalendarInfo>> Calendars(ModeSyncDbContext db, CurrentUser me, GoogleCalendarSync sync, GoogleCalendarClient google, CancellationToken ct)
    {
        var connection = await RequireAsync(db, me, ct);
        try
        {
            return await google.CalendarsAsync(await sync.AccessTokenAsync(connection, ct), ct);
        }
        catch (GoogleAuthException)
        {
            connection.NeedsReconnect = true;
            await db.SaveChangesAsync(ct);
            throw new AppException(ErrorKind.Conflict, "google_reconnect_required");
        }
    }

    private static async Task<GoogleCalendarStatus> Update(GoogleCalendarSettingsRequest r, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var c = await RequireAsync(db, me, ct);
        c.CalendarId = r.CalendarId is null ? c.CalendarId : r.CalendarId.Trim() is { Length: > 0 and <= 1024 } id ? id : throw LocationAccess.Invalid("calendar_id", "invalid");
        if (r.Types is { } types)
        {
            c.Types = types.All(GoogleCalendarConnection.AllTypes.Contains) ? [.. types.Distinct()] : throw LocationAccess.Invalid("types", "invalid");
        }

        if (r.LocationIds is { } locations)
        {
            var mine = await db.LocationMembers.Where(m => m.UserId == c.UserId).Select(m => m.LocationId).ToListAsync(ct);
            c.LocationIds = locations.All(mine.Contains) ? [.. locations.Distinct()] : throw LocationAccess.Invalid("location_ids", "not_member");
        }

        c.Paused = r.Paused ?? c.Paused;
        await db.SaveChangesAsync(ct);
        return From(c, true);
    }

    /// <summary><c>remove_events=true</c> — видалити з Google створені ModeSync події; інакше вони лишаються.</summary>
    private static async Task<IResult> Disconnect(
        [FromQuery(Name = "remove_events")] bool? removeEvents, ModeSyncDbContext db, CurrentUser me, GoogleCalendarSync sync, GoogleCalendarClient google, TokenCipher cipher, CancellationToken ct)
    {
        var c = await RequireAsync(db, me, ct);
        if (removeEvents == true)
        {
            try
            {
                await sync.RemoveAllAsync(c, ct);
            }
            catch (Exception e) when (e is GoogleAuthException or GoogleApiException or HttpRequestException)
            {
                throw new AppException(ErrorKind.Conflict, "google_events_not_removed");
            }
        }

        try
        {
            await google.RevokeAsync(cipher.Decrypt(c.RefreshToken), ct);
        }
        catch (HttpRequestException)
        {
            // Токен у нас однаково видаляється; користувач може відкликати доступ і в акаунті Google.
        }

        db.GoogleCalendarConnections.Remove(c);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<GoogleCalendarConnection> RequireAsync(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        await db.GoogleCalendarConnections.SingleOrDefaultAsync(c => c.UserId == me.UserId, ct) ?? throw new AppException(ErrorKind.NotFound, "google_calendar_not_connected");

    private static GoogleCalendarStatus From(GoogleCalendarConnection? c, bool available) => c is null
        ? new(false, available, null, [], [], false, null, null, null, false)
        : new(true, available, c.CalendarId, c.Types, c.LocationIds, c.Paused, c.ConnectedAt, c.LastSyncedAt, c.LastError, c.NeedsReconnect);
}
