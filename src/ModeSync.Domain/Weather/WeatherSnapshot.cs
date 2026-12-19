using System.Globalization;

namespace ModeSync.Domain.Weather;

/// <summary>Останній прогноз для округлених координат: резерв, коли Open-Meteo недоступний (основний кеш — Redis, 30 хв).</summary>
public class WeatherSnapshot
{
    public required string GeoKey { get; set; }

    /// <summary>Прогноз у форматі ModeSync (<see cref="Weather.Forecast"/>), JSON.</summary>
    public required string Forecast { get; set; }

    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>Координати, округлені до 0,05° (~5 км): сусідні локації ділять один запит.</summary>
    public static (double Lat, double Lng, string Key) Round(double lat, double lng)
    {
        var (rLat, rLng) = (Math.Round(lat * 20) / 20, Math.Round(lng * 20) / 20);
        return (rLat, rLng, string.Create(CultureInfo.InvariantCulture, $"{rLat:F2},{rLng:F2}"));
    }
}
