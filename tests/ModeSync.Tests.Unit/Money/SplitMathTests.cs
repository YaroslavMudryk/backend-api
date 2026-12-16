using ModeSync.Domain.Money;
using ModeSync.Domain.Shopping;

namespace ModeSync.Tests.Unit.Money;

public sealed class SplitMathTests
{
    private static readonly Guid A = Guid.CreateVersion7();

    private static readonly Guid B = Guid.CreateVersion7();

    private static readonly Guid C = Guid.CreateVersion7();

    [Fact]
    public void Hundred_for_three_leaves_the_extra_cent_to_the_last()
    {
        var shares = SplitMath.Split(100m, SplitMode.EqualAll, [A, B, C]);

        Assert.Equal([33.33m, 33.33m, 33.34m], [shares[A], shares[B], shares[C]]);
    }

    [Theory]
    [InlineData("0.01")]
    [InlineData("0.02")]
    [InlineData("10")]
    [InlineData("99.99")]
    [InlineData("1234567.89")]
    public void Equal_shares_always_add_up_to_the_amount(string value)
    {
        var amount = decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(amount, SplitMath.Split(amount, SplitMode.EqualSelected, [A, B, C]).Values.Sum());
    }

    [Fact]
    public void Percents_must_total_100_and_keep_cents_exact()
    {
        var shares = SplitMath.Split(10m, SplitMode.Percent, [], new Dictionary<Guid, decimal> { [A] = 33.3m, [B] = 33.3m, [C] = 33.4m });

        Assert.Equal((3.33m, 3.33m, 3.34m), (shares[A], shares[B], shares[C]));
        Assert.Throws<ArgumentException>(() => SplitMath.Split(10m, SplitMode.Percent, [], new Dictionary<Guid, decimal> { [A] = 50m, [B] = 40m }));
    }

    [Fact]
    public void Custom_amounts_must_match_the_total_exactly()
    {
        Assert.Equal(70m, SplitMath.Split(100m, SplitMode.CustomAmounts, [], new Dictionary<Guid, decimal> { [A] = 30m, [B] = 70m })[B]);
        Assert.Throws<ArgumentException>(() => SplitMath.Split(100m, SplitMode.CustomAmounts, [], new Dictionary<Guid, decimal> { [A] = 30m, [B] = 69.99m }));
    }
}
