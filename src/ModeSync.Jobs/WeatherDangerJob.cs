using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Jobs;

/// <summary>
/// Щогодини: <c>weather.danger</c>, якщо в прогнозі на 24 год локації є гроза, сильна злива чи снігопад, ожеледь
/// або пориви від 20 м/с; раз на добу на локацію.
/// </summary>
public sealed class WeatherDangerJob(ModeSyncDbContext db, WeatherService weather, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var locations = await db.Locations.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking()
            .Where(l => l.GeoLat != null && l.GeoLng != null).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var location in locations)
        {
            var forecast = await weather.GetAsync(location.GeoLat!.Value, location.GeoLng!.Value, cancellationToken);
            if (forecast?.Forecast.Danger() is not { } kind)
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
}
