using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Weather;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Infrastructure.Weather;

public sealed record WeatherResult(string GeoKey, string Forecast, DateTimeOffset FetchedAt, bool Stale);

/// <summary>
/// Погода з Open-Meteo на запит: кеш у Redis на 30 хв за округленими координатами, останній знімок у PostgreSQL —
/// на випадок, коли джерело чи Redis недоступні.
/// </summary>
public sealed class WeatherService(HttpClient http, IConnectionMultiplexer redis, ModeSyncDbContext db, IntegrationMeter meter, TimeProvider time)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(30);

    /// <summary>Open-Meteo дозволяє 10 000 на добу; лишаємо запас.</summary>
    public const int DailyCap = 9000;

    public const string Attribution = "Open-Meteo";

    public const string AttributionUrl = "https://open-meteo.com";

    private const string Query =
        "&current=temperature_2m,apparent_temperature,relative_humidity_2m,is_day,weather_code,wind_speed_10m,precipitation" +
        "&hourly=temperature_2m,weather_code,precipitation_probability,wind_gusts_10m&forecast_hours=24" +
        "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset&forecast_days=7&timezone=auto";

    public async Task<WeatherResult?> GetAsync(double lat, double lng, CancellationToken ct)
    {
        var (rLat, rLng, key) = WeatherSnapshot.Round(lat, lng);
        var cache = $"weather:{key}";
        var cached = await TryAsync(() => redis.GetDatabase().StringGetAsync(cache));
        if (cached is { HasValue: true } hit && hit.ToString().Split('\n', 2) is [var at, var body])
        {
            return new(key, body, DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), Stale: false);
        }

        var now = time.GetUtcNow();
        var day = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        await meter.StateAsync(Integration.OpenMeteo, "Open-Meteo", ct);
        if (await meter.TryCountAsync(Integration.OpenMeteo, UsageGranularity.Day, day, DailyCap, ct))
        {
            try
            {
                var url = string.Create(CultureInfo.InvariantCulture, $"v1/forecast?latitude={rLat:F2}&longitude={rLng:F2}{Query}");
                var forecast = await http.GetStringAsync(new Uri(url, UriKind.Relative), ct);
                await meter.SucceededAsync(Integration.OpenMeteo, now, ct: ct);
                await TryAsync(() => redis.GetDatabase().StringSetAsync(cache, $"{now:O}\n{forecast}", Ttl));
                var snapshot = await db.WeatherSnapshots.SingleOrDefaultAsync(s => s.GeoKey == key, ct);
                if (snapshot is null)
                {
                    db.WeatherSnapshots.Add(new WeatherSnapshot { GeoKey = key, Forecast = forecast, FetchedAt = now });
                }
                else
                {
                    (snapshot.Forecast, snapshot.FetchedAt) = (forecast, now);
                }

                await db.SaveChangesAsync(ct);
                return new(key, forecast, now, Stale: false);
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                await meter.FailedAsync(Integration.OpenMeteo, UsageGranularity.Day, day, now, e.Message, rateLimited: false, null, ct);
            }
        }

        var last = await db.WeatherSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.GeoKey == key, ct);
        return last is null ? null : new(key, last.Forecast, last.FetchedAt, Stale: true);
    }

    /// <summary>Лише з кешу чи останнього знімка, без запиту до джерела: для головного екрана, щоб він не чекав на Open-Meteo.</summary>
    public async Task<WeatherResult?> CachedAsync(double lat, double lng, CancellationToken ct)
    {
        var (_, _, key) = WeatherSnapshot.Round(lat, lng);
        var cached = await TryAsync(() => redis.GetDatabase().StringGetAsync($"weather:{key}"));
        if (cached is { HasValue: true } hit && hit.ToString().Split('\n', 2) is [var at, var body])
        {
            return new(key, body, DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), Stale: false);
        }

        var last = await db.WeatherSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.GeoKey == key, ct);
        return last is null ? null : new(key, last.Forecast, last.FetchedAt, Stale: time.GetUtcNow() - last.FetchedAt > Ttl);
    }

    /// <summary>Redis — лише кеш: недоступний Redis не ламає погоду.</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (RedisException)
        {
            return default;
        }
    }
}
