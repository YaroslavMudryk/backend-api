using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Rates;
using ModeSync.Domain.Weather;
using ModeSync.Infrastructure.Weather;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Api;
using ModeSync.Tests.Integration.Jobs;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Tests.Integration.Rates;

public sealed class RatesAndWeatherTests(Containers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Neighbouring_coordinates_share_one_open_meteo_request_and_fall_back_to_snapshot()
    {
        var calls = 0;
        var fail = false;
        using var handler = new Handler(_ =>
        {
            calls++;
            return fail ? new(HttpStatusCode.ServiceUnavailable) : Json("""{"utc_offset_seconds":7200,"current":{"temperature_2m":-1.5,"weather_code":3},"hourly":{},"daily":{}}""");
        });
        await using var node = await JobNode.StartAsync(containers, Db("weather"), services: s => s.AddHttpClient<WeatherService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        var lat = 44 + Random.Shared.Next(0, 120) * 0.05; // центр клітинки: +0,01 лишається в ній же

        var first = await WeatherAsync(node, lat, 30.5);
        var second = await WeatherAsync(node, lat + 0.01, 30.51);
        Assert.Equal(1, calls);
        Assert.Equal(first!.GeoKey, second!.GeoKey);
        Assert.False(second.Stale);

        // Redis-кеш недоступний для нових координат — і джерело лежить: віддаємо останній знімок з позначкою.
        await node.DbAsync(db => db.WeatherSnapshots.Where(s => s.GeoKey == first.GeoKey).ExecuteUpdateAsync(s => s.SetProperty(x => x.GeoKey, "0.00,0.00"), Ct));
        fail = true;
        var stale = await WeatherAsync(node, 0.01, 0.01);
        Assert.True(stale!.Stale);
        Assert.Equal((-1.5, WeatherCondition.Cloudy), (stale.Forecast.Current.Temperature, stale.Forecast.Current.Condition));
    }

    [Fact]
    public async Task One_bank_timing_out_gives_warnings_not_a_failed_run()
    {
        var mono = 0;
        using var handler = new Handler(request => request.RequestUri!.Host switch
        {
            "bank.gov.ua" => Json("""[{"r030":840,"txt":"Долар США","rate":45.3512,"cc":"USD","exchangedate":"16.12.2026"}]"""),
            "api.privatbank.ua" => throw new TaskCanceledException("timeout"),
            _ => Count(ref mono, Json("""[{"currencyCodeA":840,"currencyCodeB":980,"date":1797372073,"rateBuy":45.25,"rateSell":45.6496}]""")),
        });
        await using var node = await JobNode.StartAsync(containers, Db("fx"), services: s => s.AddHttpClient(FxRatesSync.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler));

        await node.TriggerAsync(nameof(FxRatesSyncJob));
        var run = (await node.WaitForRunsAsync(nameof(FxRatesSyncJob))).Single();
        await node.TriggerAsync(nameof(FxRatesSyncJob));
        await node.WaitForRunsAsync(nameof(FxRatesSyncJob), 2);

        Assert.Equal(JobRunStatus.SucceededWithWarnings, run.Status);
        Assert.Equal((2, 1), (run.ItemsSucceeded, run.ItemsWarned));
        var sources = await node.DbAsync(db => db.ExchangeRates.Select(r => r.Source).Distinct().ToListAsync(Ct));
        Assert.Equal([FxSource.Nbu, FxSource.Mono], sources.Order());
        Assert.Equal(1, mono);
    }

    [Fact]
    public async Task Convert_uses_the_users_source_and_side()
    {
        using var api = new ApiFactory(containers, Db("fx_api"));
        var client = api.CreateClient();
        var subject = Guid.NewGuid().ToString("N");
        client = client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            db.ExchangeRates.AddRange(
                new ExchangeRate { Currency = "USD", Source = FxSource.Nbu, RateDate = today, RateOfficial = 45.35m, FetchedAt = DateTimeOffset.UtcNow },
                new ExchangeRate { Currency = "USD", Source = FxSource.PrivatCash, RateDate = today, RateBuy = 45.00m, RateSell = 45.60m, FetchedAt = DateTimeOffset.UtcNow },
                new ExchangeRate { Currency = "USD", Source = FxSource.Mono, RateDate = today, RateBuy = 45.25m, RateSell = 45.65m, FetchedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(4535m, (await client.GetFromJsonAsync<JsonElement>("/rates/convert?amount=100&from=USD", Ct)).GetProperty("result").GetDecimal());
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync("/me", new { fx_source = "PRIVAT_CASH", fx_rate_side = "SELL" }, Ct)).StatusCode);
        var converted = await client.GetFromJsonAsync<JsonElement>("/rates/convert?amount=100&from=USD", Ct);
        Assert.Equal(4560m, converted.GetProperty("result").GetDecimal());
        Assert.Equal("PRIVAT_CASH", converted.GetProperty("source").GetString());

        var table = await client.GetFromJsonAsync<JsonElement>("/rates?codes=USD", Ct);
        var best = table.EnumerateArray().Single(r => r.GetProperty("best_buy").GetBoolean());
        Assert.Equal("MONO", best.GetProperty("source").GetString());
        Assert.Equal("PRIVAT_CASH", table.EnumerateArray().Single(r => r.GetProperty("best_sell").GetBoolean()).GetProperty("source").GetString());
    }

    private static string Db(string name) => name + "_" + Guid.NewGuid().ToString("N")[..10];

    private static HttpResponseMessage Count(ref int counter, HttpResponseMessage response)
    {
        counter++;
        return response;
    }

    [Fact]
    public async Task Geocoder_finds_settlements_with_coordinates_and_caches_the_answer()
    {
        var calls = 0;
        using var handler = new Handler(request =>
        {
            calls++;
            Assert.Equal("geocoding-api.open-meteo.com", request.RequestUri!.Host);
            return Json("""{"results":[{"name":"Бровари","admin1":"Київська область","country":"Україна","latitude":50.51,"longitude":30.79,"timezone":"Europe/Kyiv"}]}""");
        });
        await using var node = await JobNode.StartAsync(containers, Db("geocode"), services: s => s.AddHttpClient<WeatherService>().ConfigurePrimaryHttpMessageHandler(() => handler));
        var name = "Бровари" + Guid.NewGuid().ToString("N")[..4];

        await using var scope = node.Services.CreateAsyncScope();
        var weather = scope.ServiceProvider.GetRequiredService<WeatherService>();
        var first = await weather.GeocodeAsync(name, "uk", Ct);
        var second = await weather.GeocodeAsync(name.ToUpperInvariant(), "uk", Ct);

        Assert.Equal(1, calls);
        var place = Assert.Single(second);
        Assert.Equal(("Бровари", "Київська область", 50.51, 30.79, "Europe/Kyiv"), (place.Name, place.Region, place.Lat, place.Lng, place.TimeZone));
        Assert.Equal(first, second);
        Assert.Empty(await weather.GeocodeAsync("Б", "uk", Ct));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<WeatherResult?> WeatherAsync(JobNode node, double lat, double lng)
    {
        await using var scope = node.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WeatherService>().GetAsync(lat, lng, Ct);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
