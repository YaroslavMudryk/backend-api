using System.Text.Json;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Api.Rates;

public sealed record WeatherResponse(string GeoKey, DateTimeOffset FetchedAt, bool Stale, JsonElement Current, JsonElement Hourly, JsonElement Daily, JsonElement Units, object Attribution);

public static class WeatherEndpoints
{
    public static void MapWeatherEndpoints(this RouteGroupBuilder api) =>
        api.MapGet("/locations/{id:guid}/weather", Get).WithTags("Weather");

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

    public static WeatherResponse From(WeatherResult result)
    {
        var json = JsonElement.Parse(result.Forecast);
        JsonElement Part(string name) => json.TryGetProperty(name, out var value) ? value : default;
        return new(result.GeoKey, result.FetchedAt, result.Stale, Part("current"), Part("hourly"), Part("daily"), Part("current_units"),
            new { name = WeatherService.Attribution, url = WeatherService.AttributionUrl });
    }
}
