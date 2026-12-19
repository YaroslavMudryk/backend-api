using ModeSync.Domain.Weather;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Tests.Unit.Weather;

public sealed class OpenMeteoTests
{
    private const string Body = """
        {"utc_offset_seconds":7200,
         "current":{"temperature_2m":-1.5,"apparent_temperature":-5.2,"relative_humidity_2m":81,"is_day":1,"weather_code":73,"wind_speed_10m":4.2,"precipitation":0.3},
         "hourly":{"time":["2026-12-19T14:00","2026-12-19T15:00"],"temperature_2m":[-1.4,null],"weather_code":[73,95],"precipitation_probability":[60,80],"wind_gusts_10m":[9.1,12.0]},
         "daily":{"time":["2026-12-19"],"weather_code":[75],"temperature_2m_max":[0.4],"temperature_2m_min":[-4.1],"precipitation_probability_max":[70],"sunrise":["2026-12-19T07:53"],"sunset":["2026-12-19T15:56"]}}
        """;

    [Fact]
    public void Open_meteo_response_becomes_the_modesync_forecast()
    {
        var f = OpenMeteo.Parse(Body);

        Assert.Equal(new WeatherNow(-1.5, -5.2, 81, 4.2, 0.3, true, WeatherCondition.Snow), f.Current);
        var hour = Assert.Single(f.Hourly); // година без температури пропускається
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero), hour.Time);
        Assert.Equal((WeatherCondition.Snow, 60, 9.1), (hour.Condition, hour.PrecipitationProbability, hour.WindGusts));
        var day = Assert.Single(f.Daily);
        Assert.Equal((new DateOnly(2026, 12, 19), WeatherCondition.HeavySnow, 0.4, -4.1), (day.Date, day.Condition, day.TemperatureMax, day.TemperatureMin));
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 7, 53, 0, TimeSpan.FromHours(2)), day.Sunrise);
    }

    [Theory]
    [InlineData(0, WeatherCondition.Clear)]
    [InlineData(2, WeatherCondition.PartlyCloudy)]
    [InlineData(3, WeatherCondition.Cloudy)]
    [InlineData(48, WeatherCondition.Fog)]
    [InlineData(66, WeatherCondition.FreezingRain)]
    [InlineData(82, WeatherCondition.HeavyRain)]
    [InlineData(86, WeatherCondition.HeavySnow)]
    [InlineData(99, WeatherCondition.Thunderstorm)]
    public void Wmo_codes_map_to_conditions(int wmo, WeatherCondition expected) => Assert.Equal(expected, OpenMeteo.Condition(wmo));

    [Theory]
    [InlineData(WeatherCondition.Thunderstorm, 0, "thunderstorm")]
    [InlineData(WeatherCondition.FreezingRain, 0, "ice")]
    [InlineData(WeatherCondition.HeavySnow, 0, "snow")]
    [InlineData(WeatherCondition.HeavyRain, 0, "rain")]
    [InlineData(WeatherCondition.Rain, 21, "wind")]
    [InlineData(WeatherCondition.Snow, 19, null)]
    public void Danger_comes_from_conditions_and_gusts(WeatherCondition condition, double gust, string? expected)
    {
        var now = new WeatherNow(0, null, null, null, null, true, WeatherCondition.Clear);
        var f = new Forecast(now, [new(DateTimeOffset.UnixEpoch, 0, WeatherCondition.Clear, null, null), new(DateTimeOffset.UnixEpoch, 0, condition, null, gust)], []);
        Assert.Equal(expected, f.Danger());
    }
}
