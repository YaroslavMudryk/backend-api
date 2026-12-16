using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Users;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Money;

public sealed class ExpenseTests(Containers containers) : IDisposable
{
    private const string Groceries = "0195a000-0000-7000-8000-000000000001";

    private const string Fuel = "0195a000-0000-7000-8000-000000000007";

    private readonly ApiFactory api = new(containers, "expenses_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task Exceeded_budget_is_flagged_and_no_budget_changes_nothing()
    {
        var (me, _) = await Household.UserAsync(api, "budget");
        await me.PostAsJsonAsync("/expenses", new { amount = 900, currency = "UAH", category_id = Groceries, spent_at = Today }, Ct);
        Assert.Empty((await me.GetFromJsonAsync<JsonElement>("/budgets", Ct)).EnumerateArray());

        var created = await (await me.PostAsJsonAsync("/budgets", new { category_id = Groceries, amount = 1000, currency = "UAH" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("WARNING", 90), (created.GetProperty("state").GetString(), created.GetProperty("percent").GetInt32()));

        await me.PostAsJsonAsync("/expenses", new { amount = 100.01m, currency = "UAH", category_id = Groceries, spent_at = Today }, Ct);
        var budget = (await me.GetFromJsonAsync<JsonElement>("/budgets", Ct))[0];

        Assert.Equal(("EXCEEDED", 1000.01m), (budget.GetProperty("state").GetString(), budget.GetProperty("spent").GetDecimal()));
    }

    [Fact]
    public async Task Report_uses_the_users_currency_and_rate_source_and_keeps_cents_exact()
    {
        var (me, userId) = await Household.UserAsync(api, "report");
        await me.PatchAsJsonAsync("/me", new { fx_source = "PRIVAT_CASH", fx_rate_side = "SELL" }, Ct);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSync.Infrastructure.Persistence.ModeSyncDbContext>();
            db.ExchangeRates.AddRange(
                new ExchangeRate { Currency = "USD", Source = FxSource.Nbu, RateDate = Today, RateOfficial = 41.00m, FetchedAt = DateTimeOffset.UtcNow },
                new ExchangeRate { Currency = "USD", Source = FxSource.PrivatCash, RateDate = Today, RateBuy = 41.20m, RateSell = 41.80m, FetchedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        for (var i = 0; i < 3; i++)
        {
            await me.PostAsJsonAsync("/expenses", new { amount = 0.10m, currency = "UAH", category_id = Groceries, spent_at = Today, tags = (string[])["#Дача"] }, Ct);
        }

        await me.PostAsJsonAsync("/expenses", new { amount = 10, currency = "USD", category_id = Fuel, spent_at = Today }, Ct);
        var report = await me.GetFromJsonAsync<JsonElement>($"/expenses/report?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}", Ct);

        Assert.Equal(("UAH", 418.30m), (report.GetProperty("currency").GetString(), report.GetProperty("total").GetDecimal()));
        var groups = report.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("label").GetString()!, g => g.GetProperty("total").GetDecimal());
        Assert.Equal((418.00m, 0.30m), (groups["Транспорт"], groups["Продукти"]));
        var byTag = await me.GetFromJsonAsync<JsonElement>($"/expenses/report?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&group_by=tag", Ct);
        Assert.Contains(byTag.GetProperty("groups").EnumerateArray(), g => g.GetProperty("label").GetString() == "дача" && g.GetProperty("total").GetDecimal() == 0.30m);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.PostAsJsonAsync("/expenses", new { amount = 1.001m }, Ct)).StatusCode);
        Assert.NotEqual(Guid.Empty, userId);
    }

    public void Dispose() => api.Dispose();
}
