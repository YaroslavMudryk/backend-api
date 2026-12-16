using ModeSync.Domain.Rates;
using ModeSync.Domain.Users;

namespace ModeSync.Tests.Unit.Rates;

public sealed class FxMathTests
{
    private static readonly ExchangeRate Privat = new() { Currency = "USD", Source = FxSource.PrivatCash, RateBuy = 45.00m, RateSell = 45.60m };
    private static readonly ExchangeRate Nbu = new() { Currency = "USD", Source = FxSource.Nbu, RateOfficial = 45.3512m };
    private static readonly ExchangeRate MonoCross = new() { Currency = "GBP", Source = FxSource.Mono, RateCross = 58.6355m };

    [Theory]
    [InlineData(FxRateSide.Buy, 4500.00)]
    [InlineData(FxRateSide.Sell, 4560.00)]
    [InlineData(FxRateSide.Mid, 4530.00)]
    [InlineData(FxRateSide.Official, 4530.00)]
    public void Bank_amount_uses_the_chosen_side(FxRateSide side, decimal expected) =>
        Assert.Equal(expected, FxMath.Convert(100, "USD", "UAH", _ => FxMath.Rate(Privat, side)));

    [Fact]
    public void Official_rate_converts_both_ways()
    {
        Assert.Equal(4535.12m, FxMath.Convert(100, "USD", "UAH", _ => FxMath.Rate(Nbu, FxRateSide.Official)));
        Assert.Equal(22.05m, FxMath.Convert(1000, "UAH", "USD", _ => FxMath.Rate(Nbu, FxRateSide.Official)));
    }

    [Fact]
    public void Cross_rate_stands_in_for_missing_buy_and_sell() =>
        Assert.Equal(58.6355m, FxMath.Rate(MonoCross, FxRateSide.Sell));

    [Fact]
    public void Missing_rate_gives_no_result() => Assert.Null(FxMath.Convert(100, "USD", "PLN", c => c == "USD" ? 45m : null));
}
