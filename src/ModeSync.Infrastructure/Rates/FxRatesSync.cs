using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Rates;

public sealed record FxSourceResult(string Integration, int Rates, string? Error);

/// <summary>
/// Курси НБУ, ПриватБанку (готівка й картка) і Монобанку. Кожне джерело завантажується окремо: збій одного не зупиняє інші.
/// Монобанк — не частіше разу на 5 хв (спільно для всіх вузлів). Знімок дня перезаписується останнім.
/// </summary>
public sealed class FxRatesSync(IHttpClientFactory http, ModeSyncDbContext db, IntegrationMeter meter, TimeProvider time)
{
    public const string HttpClientName = "fx";

    public static readonly TimeSpan MonoMinInterval = TimeSpan.FromMinutes(5);

    public static readonly Uri NbuUrl = new("https://bank.gov.ua/NBUStatService/v1/statdirectory/exchange?json");

    public static readonly Uri PrivatCashUrl = new("https://api.privatbank.ua/p24api/pubinfo?json&exchange&coursid=5");

    public static readonly Uri PrivatCardUrl = new("https://api.privatbank.ua/p24api/pubinfo?json&exchange&coursid=11");

    public static readonly Uri MonoUrl = new("https://api.monobank.ua/bank/currency");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };

    public async Task<List<FxSourceResult>> SyncAsync(CancellationToken ct)
    {
        var results = new List<FxSourceResult>
        {
            await RunAsync(Integration.Nbu, "НБУ", NbuAsync, ct),
            await RunAsync(Integration.Privat, "ПриватБанк", PrivatAsync, ct),
        };
        var now = time.GetUtcNow();
        results.Add(await meter.TryStartAsync(Integration.Mono, "Монобанк", MonoMinInterval, now, ct)
            ? await RunAsync(Integration.Mono, "Монобанк", MonoAsync, ct)
            : new FxSourceResult(Integration.Mono, 0, null));
        return results;
    }

    private async Task<FxSourceResult> RunAsync(string key, string name, Func<CancellationToken, Task<List<ExchangeRate>>> load, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await meter.StateAsync(key, name, ct);
        var day = LocalTime.ToUtc(LocalTime.Today(now, Kyiv), TimeOnly.MinValue, Kyiv);
        await meter.TryCountAsync(key, UsageGranularity.Day, day, int.MaxValue, ct);
        try
        {
            var rates = await load(ct);
            await UpsertAsync(rates, ct);
            await meter.SucceededAsync(key, now, ct: ct);
            return new(key, rates.Count, null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or FormatException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            var error = e is TaskCanceledException ? "Timeout" : e.Message;
            await meter.FailedAsync(key, UsageGranularity.Day, day, now, error, rateLimited: e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }, null, ct);
            return new(key, 0, error);
        }
    }

    private static readonly TimeZoneInfo Kyiv = LocalTime.Zone("Europe/Kyiv");

    private async Task<List<ExchangeRate>> NbuAsync(CancellationToken ct)
    {
        var rows = await http.CreateClient(HttpClientName).GetFromJsonAsync<List<NbuRate>>(NbuUrl, Json, ct) ?? [];
        var now = time.GetUtcNow();
        return rows.Where(r => r.Cc is { Length: 3 } && r.Rate > 0).Select(r => new ExchangeRate
        {
            Currency = r.Cc!,
            Source = FxSource.Nbu,
            RateDate = DateOnly.ParseExact(r.Exchangedate!, "dd.MM.yyyy", CultureInfo.InvariantCulture),
            RateOfficial = r.Rate,
            FetchedAt = now,
        }).ToList();
    }

    private async Task<List<ExchangeRate>> PrivatAsync(CancellationToken ct)
    {
        var client = http.CreateClient(HttpClientName);
        var cash = await client.GetFromJsonAsync<List<PrivatRate>>(PrivatCashUrl, Json, ct) ?? [];
        var card = await client.GetFromJsonAsync<List<PrivatRate>>(PrivatCardUrl, Json, ct) ?? [];
        var now = time.GetUtcNow();
        var today = LocalTime.Today(now, Kyiv);
        return [.. Map(cash, FxSource.PrivatCash), .. Map(card, FxSource.PrivatCard)];

        IEnumerable<ExchangeRate> Map(List<PrivatRate> rows, FxSource source) => rows
            .Where(r => r.BaseCcy == ExchangeRate.Uah && r.Ccy is { Length: 3 })
            .Select(r => new ExchangeRate { Currency = r.Ccy!, Source = source, RateDate = today, RateBuy = r.Buy, RateSell = r.Sale, FetchedAt = now });
    }

    private async Task<List<ExchangeRate>> MonoAsync(CancellationToken ct)
    {
        var rows = await http.CreateClient(HttpClientName).GetFromJsonAsync<List<MonoRate>>(MonoUrl, Json, ct) ?? [];
        var codes = await db.ExchangeRates.Where(r => r.Source == FxSource.Nbu).Select(r => r.Currency).Distinct().ToListAsync(ct);
        var now = time.GetUtcNow();
        var today = LocalTime.Today(now, Kyiv);
        return rows
            .Where(r => r.CurrencyCodeB == 980 && Iso4217.Alpha(r.CurrencyCodeA) is { } code && (codes.Count == 0 || codes.Contains(code)))
            .Select(r => new ExchangeRate
            {
                Currency = Iso4217.Alpha(r.CurrencyCodeA)!,
                Source = FxSource.Mono,
                RateDate = today,
                RateBuy = r.RateBuy,
                RateSell = r.RateSell,
                RateCross = r.RateCross,
                FetchedAt = now,
            }).ToList();
    }

    private async Task UpsertAsync(List<ExchangeRate> rates, CancellationToken ct)
    {
        foreach (var group in rates.GroupBy(r => (r.Source, r.RateDate)))
        {
            var currencies = group.Select(r => r.Currency).ToList();
            var existing = await db.ExchangeRates
                .Where(r => r.Source == group.Key.Source && r.RateDate == group.Key.RateDate && currencies.Contains(r.Currency))
                .ToDictionaryAsync(r => r.Currency, ct);
            foreach (var rate in group.DistinctBy(r => r.Currency))
            {
                if (existing.TryGetValue(rate.Currency, out var old))
                {
                    (old.RateOfficial, old.RateBuy, old.RateSell, old.RateCross, old.FetchedAt) = (rate.RateOfficial, rate.RateBuy, rate.RateSell, rate.RateCross, rate.FetchedAt);
                }
                else
                {
                    db.ExchangeRates.Add(rate);
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private sealed record NbuRate(string? Cc, decimal Rate, string? Exchangedate);

    private sealed record PrivatRate(string? Ccy, [property: System.Text.Json.Serialization.JsonPropertyName("base_ccy")] string? BaseCcy, decimal? Buy, decimal? Sale);

    private sealed record MonoRate(int CurrencyCodeA, int CurrencyCodeB, decimal? RateBuy, decimal? RateSell, decimal? RateCross);
}

/// <summary>Числові коди ISO 4217 валют, які показує Монобанк і які мають сенс у застосунку.</summary>
public static class Iso4217
{
    private static readonly Dictionary<int, string> Codes = new()
    {
        [840] = "USD", [978] = "EUR", [985] = "PLN", [826] = "GBP", [756] = "CHF", [203] = "CZK", [124] = "CAD", [392] = "JPY",
        [156] = "CNY", [949] = "TRY", [348] = "HUF", [946] = "RON", [752] = "SEK", [578] = "NOK", [208] = "DKK", [36] = "AUD",
        [376] = "ILS", [784] = "AED", [933] = "BYN", [498] = "MDL", [981] = "GEL", [975] = "BGN", [941] = "RSD", [410] = "KRW",
        [356] = "INR", [764] = "THB", [702] = "SGD", [344] = "HKD", [554] = "NZD", [710] = "ZAR", [986] = "BRL", [484] = "MXN",
        [398] = "KZT", [944] = "AZN", [51] = "AMD", [860] = "UZS",
    };

    public static string? Alpha(int numeric) => Codes.GetValueOrDefault(numeric);
}
