using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Rates;

public sealed record RateResponse(
    string Currency,
    FxSource Source,
    DateOnly RateDate,
    decimal? Official,
    decimal? Buy,
    decimal? Sell,
    decimal? Cross,
    decimal? Change,
    bool BestBuy,
    bool BestSell,
    DateTimeOffset FetchedAt);

public sealed record RateHistoryPoint(DateOnly Date, decimal? Official, decimal? Buy, decimal? Sell, decimal? Cross);

public sealed record ConvertResponse(decimal Amount, string From, string To, decimal? Result, FxSource Source, FxRateSide Side, DateOnly Date);

/// <summary>Екран «Курси»: порівняльна таблиця, історія для графіка й конвертер за налаштуваннями користувача.</summary>
public static class RateEndpoints
{
    private static readonly TimeZoneInfo Kyiv = LocalTime.Zone("Europe/Kyiv");

    public static void MapRateEndpoints(this RouteGroupBuilder api)
    {
        var rates = api.MapGroup("/rates").WithTags("Rates");
        rates.MapGet("/", Table);
        rates.MapGet("/history", History);
        rates.MapGet("/convert", Convert);
    }

    /// <summary>
    /// Курс кожної валюти з кожного джерела на дату (останній відомий не пізніше неї), зміна до попереднього
    /// і найвигідніші: найвища купівля й найнижчий продаж серед банків.
    /// </summary>
    private static async Task<List<RateResponse>> Table(
        DateOnly? date, string? codes, string? sources, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var day = date ?? LocalTime.Today(time.GetUtcNow(), Kyiv);
        var currencies = codes is null
            ? await db.Users.Where(u => u.Id == me.UserId).Select(u => u.FavoriteCurrencies).SingleAsync(ct)
            : codes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(c => c.ToUpperInvariant()).ToList();
        var wanted = sources is null ? Enum.GetValues<FxSource>().ToList()
            : sources.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => LocationAccess.Code<FxSource>(s, "sources")!.Value).ToList();
        var rows = await db.ExchangeRates.AsNoTracking()
            .Where(r => currencies.Contains(r.Currency) && wanted.Contains(r.Source) && r.RateDate <= day && r.RateDate > day.AddDays(-10))
            .ToListAsync(ct);
        var table = new List<RateResponse>();
        foreach (var currency in currencies)
        {
            var latest = rows.Where(r => r.Currency == currency).GroupBy(r => r.Source)
                .Select(g => (Current: g.MaxBy(r => r.RateDate)!, Previous: g.Where(r => r.RateDate < g.Max(x => x.RateDate)).MaxBy(r => r.RateDate)))
                .OrderBy(x => x.Current.Source).ToList();
            var bestBuy = latest.Select(x => x.Current.RateBuy).Max();
            var bestSell = latest.Select(x => x.Current.RateSell).Min();
            table.AddRange(latest.Select(x => new RateResponse(
                currency, x.Current.Source, x.Current.RateDate, x.Current.RateOfficial, x.Current.RateBuy, x.Current.RateSell, x.Current.RateCross,
                x.Previous is null ? null : FxMath.Rate(x.Current, FxRateSide.Mid) - FxMath.Rate(x.Previous, FxRateSide.Mid),
                x.Current.RateBuy is { } b && b == bestBuy, x.Current.RateSell is { } s && s == bestSell, x.Current.FetchedAt)));
        }

        return table;
    }

    private static async Task<List<RateHistoryPoint>> History(
        string? code, string? source, DateOnly? from, DateOnly? to, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var currency = (code ?? throw LocationAccess.Invalid("code", "required")).ToUpperInvariant();
        var fx = LocationAccess.Code<FxSource>(source, "source") ?? FxSource.Nbu;
        var end = to ?? LocalTime.Today(time.GetUtcNow(), Kyiv);
        var start = from ?? end.AddDays(-30);
        if (end.DayNumber - start.DayNumber is < 0 or > 366)
        {
            throw LocationAccess.Invalid("from", "range_up_to_366_days");
        }

        return await db.ExchangeRates.AsNoTracking()
            .Where(r => r.Currency == currency && r.Source == fx && r.RateDate >= start && r.RateDate <= end)
            .OrderBy(r => r.RateDate)
            .Select(r => new RateHistoryPoint(r.RateDate, r.RateOfficial, r.RateBuy, r.RateSell, r.RateCross))
            .ToListAsync(ct);
    }

    /// <summary>Перерахунок за джерелом і стороною з запиту, інакше — з налаштувань користувача.</summary>
    private static async Task<ConvertResponse> Convert(
        decimal amount, string? from, string? to, DateOnly? date, string? source, string? side, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == me.UserId).Select(u => new { u.FxSource, u.FxRateSide, u.DefaultCurrency }).SingleAsync(ct);
        var fx = LocationAccess.Code<FxSource>(source, "source") ?? user.FxSource;
        var fxSide = LocationAccess.Code<FxRateSide>(side, "side") ?? user.FxRateSide;
        var (a, b) = ((from ?? "USD").ToUpperInvariant(), (to ?? user.DefaultCurrency).ToUpperInvariant());
        var day = date ?? LocalTime.Today(time.GetUtcNow(), Kyiv);
        var rates = await db.ExchangeRates.AsNoTracking()
            .Where(r => (r.Currency == a || r.Currency == b) && r.Source == fx && r.RateDate <= day && r.RateDate > day.AddDays(-10))
            .ToListAsync(ct);
        var result = FxMath.Convert(amount, a, b, c => rates.Where(r => r.Currency == c).MaxBy(r => r.RateDate) is { } r ? FxMath.Rate(r, fxSide) : null);
        return new(amount, a, b, result, fx, fxSide, day);
    }
}
