namespace ModeSync.Domain.Weather;

/// <summary>Стан погоди у власному словнику ModeSync, незалежному від постачальника прогнозу.</summary>
public enum WeatherCondition
{
    Clear,
    PartlyCloudy,
    Cloudy,
    Fog,
    Drizzle,
    Rain,
    HeavyRain,
    FreezingRain,
    Snow,
    HeavySnow,
    Thunderstorm,
}

/// <summary>Зараз: температура й «відчувається як» у °C, вологість у %, вітер у м/с, опади в мм.</summary>
public sealed record WeatherNow(double Temperature, double? FeelsLike, int? Humidity, double? WindSpeed, double? Precipitation, bool IsDay, WeatherCondition Condition);

/// <summary>Година прогнозу: імовірність опадів у %, пориви вітру в м/с.</summary>
public sealed record WeatherHour(DateTimeOffset Time, double Temperature, WeatherCondition Condition, int? PrecipitationProbability, double? WindGusts);

public sealed record WeatherDay(DateOnly Date, double TemperatureMax, double TemperatureMin, WeatherCondition Condition, int? PrecipitationProbability, DateTimeOffset? Sunrise, DateTimeOffset? Sunset);

/// <summary>Прогноз у форматі ModeSync: поточна погода, 24 години й 7 днів. Кожен постачальник перетворює свою відповідь у нього.</summary>
public sealed record Forecast(WeatherNow Current, List<WeatherHour> Hourly, List<WeatherDay> Daily)
{
    /// <summary>Пориви від 20 м/с — небезпечні.</summary>
    public const double DangerGust = 20;

    /// <summary>Найнебезпечніше явище в погодинному прогнозі («thunderstorm», «ice», «snow», «rain», «wind») або <c>null</c>.</summary>
    public string? Danger()
    {
        bool Any(WeatherCondition c) => Hourly.Exists(h => h.Condition == c);
        return Any(WeatherCondition.Thunderstorm) ? "thunderstorm"
            : Any(WeatherCondition.FreezingRain) ? "ice"
            : Any(WeatherCondition.HeavySnow) ? "snow"
            : Any(WeatherCondition.HeavyRain) ? "rain"
            : Hourly.Exists(h => h.WindGusts >= DangerGust) ? "wind"
            : null;
    }
}
