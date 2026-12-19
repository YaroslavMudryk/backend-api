using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Weather;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Infrastructure.Weather;

public sealed record WeatherResult(string GeoKey, Forecast Forecast, DateTimeOffset FetchedAt, bool Stale);

/// <summary>Населений пункт з геокодера Open-Meteo: назва, область, координати й часовий пояс.</summary>
public sealed record GeoPlace(string Name, string? Region, string? Country, double Lat, double Lng, string? TimeZone);

/// <summary>
/// Погода з Open-Meteo на запит: кеш у Redis на 30 хв за округленими координатами, останній знімок у PostgreSQL —
/// на випадок, коли джерело чи Redis недоступні. Кеш і знімок зберігають прогноз уже у форматі ModeSync
/// (<see cref="Forecast"/>), тож інший постачальник змінює лише запит і <see cref="OpenMeteo.Parse"/>.
/// </summary>
public sealed class WeatherService(HttpClient http, IConnectionMultiplexer redis, ModeSyncDbContext db, IntegrationMeter meter, TimeProvider time)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(30);

    /// <summary>Open-Meteo дозволяє 10 000 на добу; лишаємо запас.</summary>
    public const int DailyCap = 9000;

    public const string Attribution = "Open-Meteo";

    public const string AttributionUrl = "https://open-meteo.com";

    /// <summary>Геокодер — окремий хост Open-Meteo; у тестах підміняється обробником HTTP.</summary>
    public const string GeocodingUrl = "https://geocoding-api.open-meteo.com/";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static string CacheKey(string geoKey) => $"weather:v2:{geoKey}";

    private static Forecast Read(string json) => JsonSerializer.Deserialize<Forecast>(json, Json)!;

    public async Task<WeatherResult?> GetAsync(double lat, double lng, CancellationToken ct)
    {
        var (rLat, rLng, key) = WeatherSnapshot.Round(lat, lng);
        var cache = CacheKey(key);
        var cached = await TryAsync(() => redis.GetDatabase().StringGetAsync(cache));
        if (cached is { HasValue: true } hit && hit.ToString().Split('\n', 2) is [var at, var body])
        {
            return new(key, Read(body), DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), Stale: false);
        }

        var now = time.GetUtcNow();
        var day = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        await meter.StateAsync(Integration.OpenMeteo, "Open-Meteo", ct);
        if (await meter.TryCountAsync(Integration.OpenMeteo, UsageGranularity.Day, day, DailyCap, ct))
        {
            try
            {
                var url = string.Create(CultureInfo.InvariantCulture, $"v1/forecast?latitude={rLat:F2}&longitude={rLng:F2}{OpenMeteo.Query}");
                var parsed = OpenMeteo.Parse(await http.GetStringAsync(new Uri(url, UriKind.Relative), ct));
                var forecast = JsonSerializer.Serialize(parsed, Json);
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
                return new(key, parsed, now, Stale: false);
            }
            catch (Exception e) when (e is HttpRequestException || e is JsonException || e is KeyNotFoundException || e is InvalidOperationException
                || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                await meter.FailedAsync(Integration.OpenMeteo, UsageGranularity.Day, day, now, e.Message, rateLimited: false, null, ct);
            }
        }

        var last = await db.WeatherSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.GeoKey == key, ct);
        return last is null ? null : new(key, Read(last.Forecast), last.FetchedAt, Stale: true);
    }

    /// <summary>
    /// Пошук населеного пункту за назвою (Open-Meteo Geocoding, мова інтерфейсу). Відповідь кешується в Redis на тиждень;
    /// запити рахуються в той самий денний ліміт Open-Meteo.
    /// </summary>
    public async Task<List<GeoPlace>> GeocodeAsync(string query, string language, CancellationToken ct)
    {
        var q = query.Trim();
        if (q.Length < 2)
        {
            return [];
        }

        var cache = $"geocode:{language}:{q.ToLowerInvariant()}";
        if (await TryAsync(() => redis.GetDatabase().StringGetAsync(cache)) is { HasValue: true } hit)
        {
            return JsonSerializer.Deserialize<List<GeoPlace>>(hit.ToString()) ?? [];
        }

        var now = time.GetUtcNow();
        var day = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        await meter.StateAsync(Integration.OpenMeteo, "Open-Meteo", ct);
        if (!await meter.TryCountAsync(Integration.OpenMeteo, UsageGranularity.Day, day, DailyCap, ct))
        {
            return [];
        }

        try
        {
            var url = $"{GeocodingUrl}v1/search?name={Uri.EscapeDataString(q)}&count=8&language={Uri.EscapeDataString(language)}&format=json";
            using var json = JsonDocument.Parse(await http.GetStringAsync(new Uri(url), ct));
            var places = json.RootElement.TryGetProperty("results", out var results)
                ? results.EnumerateArray().Select(r => new GeoPlace(
                    r.GetProperty("name").GetString()!, Str(r, "admin1"), Str(r, "country"),
                    r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(), Str(r, "timezone"))).ToList()
                : [];
            await meter.SucceededAsync(Integration.OpenMeteo, now, ct: ct);
            await TryAsync(() => redis.GetDatabase().StringSetAsync(cache, JsonSerializer.Serialize(places), TimeSpan.FromDays(7)));
            return places;
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            await meter.FailedAsync(Integration.OpenMeteo, UsageGranularity.Day, day, now, e.Message, rateLimited: false, null, ct);
            return [];
        }

        static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
    }

    /// <summary>Лише з кешу чи останнього знімка, без запиту до джерела: для головного екрана, щоб він не чекав на Open-Meteo.</summary>
    public async Task<WeatherResult?> CachedAsync(double lat, double lng, CancellationToken ct)
    {
        var (_, _, key) = WeatherSnapshot.Round(lat, lng);
        var cached = await TryAsync(() => redis.GetDatabase().StringGetAsync(CacheKey(key)));
        if (cached is { HasValue: true } hit && hit.ToString().Split('\n', 2) is [var at, var body])
        {
            return new(key, Read(body), DateTimeOffset.Parse(at, CultureInfo.InvariantCulture), Stale: false);
        }

        var last = await db.WeatherSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.GeoKey == key, ct);
        return last is null ? null : new(key, Read(last.Forecast), last.FetchedAt, Stale: time.GetUtcNow() - last.FetchedAt > Ttl);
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
