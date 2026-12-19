using System.Globalization;
using System.Text.Json;
using ModeSync.Domain.Weather;

namespace ModeSync.Infrastructure.Weather;

/// <summary>Відповідь Open-Meteo (<c>timezone=auto</c>, вітер у м/с) → <see cref="Forecast"/>.</summary>
public static class OpenMeteo
{
    public const string Query =
        "&current=temperature_2m,apparent_temperature,relative_humidity_2m,is_day,weather_code,wind_speed_10m,precipitation" +
        "&hourly=temperature_2m,weather_code,precipitation_probability,wind_gusts_10m&forecast_hours=24" +
        "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset&forecast_days=7" +
        "&timezone=auto&wind_speed_unit=ms";

    public static Forecast Parse(string body)
    {
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        var offset = TimeSpan.FromSeconds(root.TryGetProperty("utc_offset_seconds", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetInt32() : 0);
        DateTimeOffset Local(string local) => new(DateTime.Parse(local, CultureInfo.InvariantCulture), offset);

        var c = root.GetProperty("current");
        var current = new WeatherNow(
            c.GetProperty("temperature_2m").GetDouble(), Num(c, "apparent_temperature"), (int?)Num(c, "relative_humidity_2m"), Num(c, "wind_speed_10m"),
            Num(c, "precipitation"), Num(c, "is_day") != 0, Condition((int?)Num(c, "weather_code") ?? 3));

        var hourly = new List<WeatherHour>();
        if (root.TryGetProperty("hourly", out var h) && h.TryGetProperty("time", out var hTimes))
        {
            for (var i = 0; i < hTimes.GetArrayLength(); i++)
            {
                if (At(h, "temperature_2m", i) is not { } t)
                {
                    continue;
                }

                hourly.Add(new(Local(hTimes[i].GetString()!), t, Condition((int?)At(h, "weather_code", i) ?? 3), (int?)At(h, "precipitation_probability", i), At(h, "wind_gusts_10m", i)));
            }
        }

        var daily = new List<WeatherDay>();
        if (root.TryGetProperty("daily", out var d) && d.TryGetProperty("time", out var dTimes))
        {
            for (var i = 0; i < dTimes.GetArrayLength(); i++)
            {
                if (At(d, "temperature_2m_max", i) is not { } max || At(d, "temperature_2m_min", i) is not { } min)
                {
                    continue;
                }

                daily.Add(new(DateOnly.Parse(dTimes[i].GetString()!, CultureInfo.InvariantCulture), max, min, Condition((int?)At(d, "weather_code", i) ?? 3),
                    (int?)At(d, "precipitation_probability_max", i), Str(d, "sunrise", i) is { } rise ? Local(rise) : null, Str(d, "sunset", i) is { } set ? Local(set) : null));
            }
        }

        return new(current, hourly, daily);
    }

    /// <summary>Код погоди WMO → стан ModeSync.</summary>
    public static WeatherCondition Condition(int wmo) => wmo switch
    {
        0 => WeatherCondition.Clear,
        1 or 2 => WeatherCondition.PartlyCloudy,
        45 or 48 => WeatherCondition.Fog,
        51 or 53 or 55 => WeatherCondition.Drizzle,
        56 or 57 or 66 or 67 => WeatherCondition.FreezingRain,
        61 or 63 or 80 or 81 => WeatherCondition.Rain,
        65 or 82 => WeatherCondition.HeavyRain,
        71 or 73 or 77 or 85 => WeatherCondition.Snow,
        75 or 86 => WeatherCondition.HeavySnow,
        95 or 96 or 99 => WeatherCondition.Thunderstorm,
        _ => WeatherCondition.Cloudy,
    };

    private static double? Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static double? At(JsonElement e, string name, int i) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array && i < a.GetArrayLength() && a[i].ValueKind == JsonValueKind.Number ? a[i].GetDouble() : null;

    private static string? Str(JsonElement e, string name, int i) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array && i < a.GetArrayLength() && a[i].ValueKind == JsonValueKind.String ? a[i].GetString() : null;
}
