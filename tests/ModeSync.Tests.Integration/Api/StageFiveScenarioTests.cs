using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;

namespace ModeSync.Tests.Integration.Api;

/// <summary>Етап 5 наскрізно: список покупок на трьох → витрата → два борги → погашення з підтвердженням.</summary>
public sealed class StageFiveScenarioTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "stage5_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Purchase_for_three_creates_two_debts_that_close_after_confirmed_repayment()
    {
        var home = await Household.CreateAsync(api);
        var (bob, _) = await home.MemberAsync(LocationRole.Member, "bob");
        var (eve, _) = await home.MemberAsync(LocationRole.Member, "eve");
        var list = (await Json(await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists",
            new { title = "На вихідні", currency = "UAH", default_split_mode = "EQUAL_ALL" }, Ct))).GetProperty("id").GetGuid();
        await bob.PostAsJsonAsync($"/shopping-lists/{list}/items",
            new { items = new object[] { new { name = "М'ясо", actual_price = 450.50m }, new { name = "Вугілля", actual_price = 149.50m } } }, Ct);
        foreach (var item in (await home.Owner.GetFromJsonAsync<JsonElement>($"/shopping-lists/{list}", Ct)).GetProperty("items").EnumerateArray())
        {
            await home.Owner.PatchAsJsonAsync($"/shopping-items/{item.GetProperty("id").GetGuid()}", new { is_bought = true }, Ct);
        }

        var completed = await Json(await home.Owner.PostAsync($"/shopping-lists/{list}/complete", null, Ct));
        var expense = completed.GetProperty("expense");
        Assert.Equal(("COMPLETED", 600m), (completed.GetProperty("list").GetProperty("status").GetString(), expense.GetProperty("amount").GetDecimal()));

        var owed = (await home.Owner.GetFromJsonAsync<JsonElement>("/debts?direction=OWES_ME", Ct)).EnumerateArray().ToList();
        Assert.Equal(2, owed.Count);
        Assert.All(owed, d => Assert.Equal(200m, d.GetProperty("amount").GetDecimal()));

        foreach (var debtor in (HttpClient[])[bob, eve])
        {
            var debt = (await debtor.GetFromJsonAsync<JsonElement>("/debts", Ct)).EnumerateArray().Single();
            var paid = await Json(await debtor.PostAsJsonAsync($"/debts/{debt.GetProperty("id").GetGuid()}/payments", new { amount = 200 }, Ct));
            await Json(await home.Owner.PostAsync($"/debt-payments/{paid.GetProperty("payments")[0].GetProperty("id").GetGuid()}/confirm", null, Ct));
        }

        Assert.All((await home.Owner.GetFromJsonAsync<JsonElement>("/debts", Ct)).EnumerateArray(), d => Assert.Equal("SETTLED", d.GetProperty("status").GetString()));
        Assert.Empty((await home.Owner.GetFromJsonAsync<JsonElement>($"/locations/{home.Location}/balances", Ct)).EnumerateArray());
        Assert.Equal(600m, (await home.Owner.GetFromJsonAsync<JsonElement>("/expenses/report", Ct)).GetProperty("total").GetDecimal());
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public void Dispose() => api.Dispose();
}
