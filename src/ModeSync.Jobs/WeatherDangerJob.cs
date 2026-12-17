using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Jobs;

/// <summary>
/// Щогодини: <c>weather.danger</c>, якщо в прогнозі на 24 год локації є гроза, сильна злива чи снігопад, ожеледь
/// або пориви від 20 м/с (72 км/год); раз на добу на локацію.
/// </summary>
public sealed class WeatherDangerJob(ModeSyncDbContext db, WeatherService weather, TimeProvider time) : TrackedJob
{
    public const double GustKmh = 72;

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var locations = await db.Locations.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking()
            .Where(l => l.GeoLat != null && l.GeoLng != null).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var location in locations)
        {
            var forecast = await weather.GetAsync(location.GeoLat!.Value, location.GeoLng!.Value, cancellationToken);
            if (forecast is null || Danger(forecast.Forecast) is not { } kind)
            {
                continue;
            }

            var date = LocalTime.Today(now, LocalTime.Zone(location.TimeZone));
            var draft = new NotificationDraft("weather.danger", "@notify.weather_danger", $"@notify.weather_{kind}", "location", location.Id,
                $"weather.danger:{location.Id}:{date:yyyy-MM-dd}", Once: true, Args: [location.Name]);
            sent += await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, location.Id, cancellationToken), location.Id, null, now, cancellationToken);
        }

        run.Metric("sent", sent);
        run.Summary = $"Weather danger notifications: {sent}";
    }

    /// <summary>Найнебезпечніше явище в погодинному прогнозі Open-Meteo (коди WMO) або <c>null</c>.</summary>
    public static string? Danger(string forecast)
    {
        using var json = JsonDocument.Parse(forecast);
        if (!json.RootElement.TryGetProperty("hourly", out var hourly))
        {
            return null;
        }

        var codes = hourly.TryGetProperty("weather_code", out var c) ? c.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToList() : [];
        var gusts = hourly.TryGetProperty("wind_gusts_10m", out var g) ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToList() : [];
        return codes.Any(x => x is 95 or 96 or 99) ? "thunderstorm"
            : codes.Any(x => x is 56 or 57 or 66 or 67) ? "ice"
            : codes.Any(x => x is 75 or 86) ? "snow"
            : codes.Any(x => x is 65 or 82) ? "rain"
            : gusts.Any(x => x >= GustKmh) ? "wind"
            : null;
    }
}
