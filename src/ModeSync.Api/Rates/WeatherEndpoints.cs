using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Domain.Weather;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Api.Rates;

/// <summary>
/// Погода у форматі ModeSync, незалежному від постачальника: температура в °C, вітер у м/с, опади в мм, імовірності в %;
/// <c>condition</c> — власний словник станів погоди.
/// </summary>
public sealed record WeatherResponse(string GeoKey, DateTimeOffset FetchedAt, bool Stale, WeatherNow Current, List<WeatherHour> Hourly, List<WeatherDay> Daily, WeatherAttribution Attribution);

public sealed record WeatherAttribution(string Name, string Url);

public static class WeatherEndpoints
{
    public static void MapWeatherEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/locations/{id:guid}/weather", Get).WithTags("Weather");
        api.MapGet("/geocode", Geocode).WithTags("Weather").RequireRateLimiting("geocode");
    }

    /// <summary>Пошук населеного пункту для координат погоди й часового поясу локації.</summary>
    private static async Task<List<GeoPlace>> Geocode(string? q, CurrentUser me, ModeSyncDbContext db, WeatherService weather, CancellationToken ct)
    {
        var language = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Language).SingleAsync(ct);
        return await weather.GeocodeAsync(q ?? "", language, ct);
    }

    /// <summary>Поточна погода, 24 години й 7 днів за координатами локації.</summary>
    private static async Task<WeatherResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, WeatherService weather, CancellationToken ct)
    {
        var location = (await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct)).Location;
        if (location is not { GeoLat: { } lat, GeoLng: { } lng })
        {
            throw new AppException(ErrorKind.Conflict, "location_has_no_coordinates");
        }

        var result = await weather.GetAsync(lat, lng, ct) ?? throw new AppException(ErrorKind.Unavailable, "weather_unavailable");
        return From(result);
    }

    public static WeatherResponse From(WeatherResult result) =>
        new(result.GeoKey, result.FetchedAt, result.Stale, result.Forecast.Current, result.Forecast.Hourly, result.Forecast.Daily,
            new(WeatherService.Attribution, WeatherService.AttributionUrl));
}
