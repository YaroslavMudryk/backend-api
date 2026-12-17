using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Infrastructure.Persistence;
using Quartz;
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
    public async Task Recurring_expense_appears_exactly_once_per_period()
    {
        var (me, userId) = await Household.UserAsync(api, "rent");
        var start = Today.AddDays(-3);
        var template = (await (await me.PostAsJsonAsync("/expenses", new { amount = 120, currency = "UAH", category_id = Groceries, spent_at = start, recurrence_rule = "FREQ=DAILY" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        await RunJobAsync("RecurringExpenseJob");
        var first = await CopiesAsync(template);
        await RunJobAsync("RecurringExpenseJob");

        Assert.InRange(first.Count, 3, 4);
        Assert.Equal(first, await CopiesAsync(template));
        Assert.Equal([.. Enumerable.Range(1, first.Count).Select(n => start.AddDays(n))], first);
    }

    [Fact]
    public async Task Import_previews_rows_with_errors_and_creates_only_on_commit()
    {
        var home = await Household.CreateAsync(api);
        const string contacts = "name;phone\nОля;+380501112233\n;+380000\n";
        var preview = await (await home.Owner.PostAsJsonAsync("/imports/contacts", new { csv = contacts }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((1, 0), (preview.GetProperty("valid").GetInt32(), preview.GetProperty("created").GetInt32()));
        Assert.Equal("required", preview.GetProperty("rows")[1].GetProperty("errors").GetProperty("name").GetString());
        Assert.Empty((await home.Owner.GetFromJsonAsync<JsonElement>("/contacts", Ct)).EnumerateArray());

        var commit = await (await home.Owner.PostAsJsonAsync("/imports/contacts", new { csv = contacts, commit = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(1, commit.GetProperty("created").GetInt32());
        Assert.Equal("Оля", (await home.Owner.GetFromJsonAsync<JsonElement>("/contacts", Ct))[0].GetProperty("name").GetString());

        const string expenses = "date,amount,currency,description\n01.12.2026,\"1 250,50\",UAH,\"Ремонт, фарба\"\n2026-12-02,abc,UAH,x\n";
        var spent = await (await home.Owner.PostAsJsonAsync("/imports/expenses", new { csv = expenses, commit = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal((1, "not_a_number"), (spent.GetProperty("created").GetInt32(), spent.GetProperty("rows")[1].GetProperty("errors").GetProperty("amount").GetString()));
        var expense = (await home.Owner.GetFromJsonAsync<JsonElement>("/expenses?from=2026-12-01&to=2026-12-01", Ct))[0];
        Assert.Equal((1250.50m, "Ремонт, фарба"), (expense.GetProperty("amount").GetDecimal(), expense.GetProperty("description").GetString()));

        const string recipes = "title,servings,ingredients,steps\nМлинці,4,Борошно 200 г; Яйця 2; Сіль,Змішати | Смажити\n";
        var cooked = await (await home.Owner.PostAsJsonAsync("/imports/recipes", new { csv = recipes, commit = true, location_id = home.Location }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(1, cooked.GetProperty("created").GetInt32());
        var recipe = (await home.Owner.GetFromJsonAsync<JsonElement>("/recipes", Ct))[0];
        Assert.Equal([("Борошно", 200m, "г"), ("Яйця", 2m, null), ("Сіль", (decimal?)null, null)], recipe.GetProperty("ingredients").EnumerateArray()
            .Select(i => (i.GetProperty("name").GetString(), i.GetProperty("quantity").ValueKind == JsonValueKind.Null ? null : (decimal?)i.GetProperty("quantity").GetDecimal(), i.GetProperty("unit").GetString())));
        Assert.Equal(["Змішати", "Смажити"], recipe.GetProperty("steps").EnumerateArray().Select(x => x.GetString()));
    }

    private async Task<List<DateOnly>> CopiesAsync(Guid template)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        return await db.Expenses.Where(e => e.TemplateId == template).OrderBy(e => e.SpentAt).Select(e => e.SpentAt).ToListAsync(Ct);
    }

    /// <summary>Запускає фонову задачу й чекає, поки завершиться ще один її запуск.</summary>
    private async Task RunJobAsync(string name)
    {
        async Task<int> RunsAsync()
        {
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            return await db.JobRuns.CountAsync(r => r.JobKey == name && r.Status != ModeSync.Domain.Jobs.JobRunStatus.Running, Ct);
        }

        var done = await RunsAsync();
        var scheduler = await api.Services.GetRequiredService<ISchedulerFactory>().GetScheduler(Ct);
        await scheduler.TriggerJob(new JobKey(name), Ct);
        for (var i = 0; i < 100 && await RunsAsync() == done; i++)
        {
            await Task.Delay(100, Ct);
        }
    }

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
