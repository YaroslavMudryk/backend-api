using ModeSync.Domain.Money;

namespace ModeSync.Tests.Unit.Money;

public sealed class ExpenseReportTests
{
    private static readonly DateOnly Early = new(2026, 12, 3);

    private static readonly DateOnly Late = new(2026, 12, 20);

    [Fact]
    public void Month_in_two_currencies_is_summed_in_the_users_currency_at_each_days_rate()
    {
        // Долар подорожчав за місяць: кожна витрата перераховується за курсом свого дня.
        decimal? Rate(string currency, DateOnly date) => currency == "USD" ? date < Late ? 41.50m : 42.00m : null;
        ExpenseReport.Line[] lines =
        [
            new("food", 1200.50m, "UAH", Early),
            new("food", 10m, "USD", Early),
            new("transport", 20.25m, "USD", Late),
            new("transport", 300m, "UAH", Late),
        ];

        var report = ExpenseReport.Build(lines, "UAH", Rate);

        Assert.Equal(1200.50m + 415.00m + 850.50m + 300m, report.Total);
        Assert.Equal([("transport", 1150.50m), ("food", 1615.50m)], report.Groups.Select(g => (g.Key, g.Total)).OrderBy(g => g.Total));
        Assert.Equal(0, report.Unconverted);
    }

    [Fact]
    public void Expense_without_a_rate_is_counted_apart_not_dropped_silently()
    {
        var report = ExpenseReport.Build([new("x", 100m, "UAH", Early), new("x", 5m, "PLN", Early)], "UAH", (_, _) => null);

        Assert.Equal((100m, 1), (report.Total, report.Unconverted));
    }

    [Fact]
    public void Report_in_dollars_divides_by_the_dollar_rate()
    {
        var report = ExpenseReport.Build([new("x", 4150m, "UAH", Early)], "USD", (c, _) => c == "USD" ? 41.50m : null);

        Assert.Equal(100.00m, report.Total);
    }

    [Theory]
    [InlineData(7999, "Ok")]
    [InlineData(8000, "Warning")]
    [InlineData(10000, "Warning")]
    [InlineData(10000.01, "Exceeded")]
    public void Budget_state_follows_the_warning_threshold(decimal spent, string state)
    {
        var budget = new ExpenseBudget { Amount = 10000m, Currency = "UAH" };

        Assert.Equal(state, budget.StateFor(spent).ToString());
    }
}
