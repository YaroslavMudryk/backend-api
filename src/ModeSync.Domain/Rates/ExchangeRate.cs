using ModeSync.Domain.Users;

namespace ModeSync.Domain.Rates;

/// <summary>Курс валюти до гривні з одного джерела на дату; банківський — останній знімок дня.</summary>
public class ExchangeRate
{
    public const string Uah = "UAH";

    public required string Currency { get; set; }

    public string BaseCurrency { get; set; } = Uah;

    public FxSource Source { get; set; }

    public DateOnly RateDate { get; set; }

    public decimal? RateOfficial { get; set; }

    public decimal? RateBuy { get; set; }

    public decimal? RateSell { get; set; }

    /// <summary>Крос-курс Монобанку, коли купівлі й продажу немає.</summary>
    public decimal? RateCross { get; set; }

    public DateTimeOffset FetchedAt { get; set; }
}

public static class FxMath
{
    /// <summary>
    /// Курс за стороною: офіційний — офіційний (для банку — середній); купівля / продаж — свій бік, інакше крос;
    /// середній — середнє купівлі й продажу, інакше офіційний чи крос.
    /// </summary>
    public static decimal? Rate(ExchangeRate rate, FxRateSide side) => side switch
    {
        FxRateSide.Official => rate.RateOfficial ?? Mid(rate),
        FxRateSide.Buy => rate.RateBuy ?? rate.RateCross ?? rate.RateOfficial,
        FxRateSide.Sell => rate.RateSell ?? rate.RateCross ?? rate.RateOfficial,
        _ => Mid(rate) ?? rate.RateOfficial,
    };

    /// <summary>
    /// Перерахунок через гривню: сума × курс(з) ÷ курс(в). <paramref name="rateOf"/> дає курс валюти до гривні; для UAH — 1.
    /// <c>null</c>, якщо котрогось курсу немає.
    /// </summary>
    public static decimal? Convert(decimal amount, string from, string to, Func<string, decimal?> rateOf)
    {
        var a = from == ExchangeRate.Uah ? 1m : rateOf(from);
        var b = to == ExchangeRate.Uah ? 1m : rateOf(to);
        return a is { } x && b is { } y && y != 0 ? Math.Round(amount * x / y, 2, MidpointRounding.AwayFromZero) : null;
    }

    private static decimal? Mid(ExchangeRate rate) =>
        rate is { RateBuy: { } buy, RateSell: { } sell } ? Math.Round((buy + sell) / 2, 6) : rate.RateCross;
}
