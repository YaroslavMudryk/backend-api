using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Money;

public sealed class DebtTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "debts_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Shared_expense_creates_debts_and_repayment_waits_for_the_creditors_confirmation()
    {
        var home = await Household.CreateAsync(api);
        var (bob, bobId) = await home.MemberAsync(LocationRole.Member, "bob");
        var (eve, eveId) = await home.MemberAsync(LocationRole.Member, "eve");
        var expense = await Json(await home.Owner.PostAsJsonAsync("/expenses", new
        {
            amount = 100, currency = "UAH", location_id = home.Location, split_mode = "EQUAL_SELECTED", user_ids = (Guid[])[home.OwnerId, bobId, eveId], description = "Вечеря",
        }, Ct));
        Assert.Equal([33.33m, 33.33m, 33.34m], expense.GetProperty("shares").EnumerateArray().Select(s => s.GetProperty("amount").GetDecimal()));

        var bobDebt = (await bob.GetFromJsonAsync<JsonElement>("/debts", Ct)).EnumerateArray().Single();
        Assert.Equal(("I_OWE", 33.33m, home.OwnerId), (bobDebt.GetProperty("direction").GetString(), bobDebt.GetProperty("remaining_amount").GetDecimal(), bobDebt.GetProperty("counterparty_user_id").GetGuid()));
        var summary = (await home.Owner.GetFromJsonAsync<JsonElement>("/debts/summary", Ct))[0];
        Assert.Equal(66.67m, summary.GetProperty("owed_to_me").GetDecimal());

        // Боржник позначає погашення: зараховано, але борг не закрито, доки кредитор не підтвердить.
        var debtId = bobDebt.GetProperty("id").GetGuid();
        var paid = await Json(await bob.PostAsJsonAsync($"/debts/{debtId}/payments", new { amount = 33.33m }, Ct));
        Assert.Equal((0m, "PARTIALLY_PAID", true), (paid.GetProperty("remaining_amount").GetDecimal(), paid.GetProperty("status").GetString(), paid.GetProperty("awaiting_confirmation").GetBoolean()));
        var paymentId = paid.GetProperty("payments")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.PostAsync($"/debt-payments/{paymentId}/confirm", null, Ct)).StatusCode);

        var confirmed = await Json(await home.Owner.PostAsync($"/debt-payments/{paymentId}/confirm", null, Ct));
        Assert.Equal("SETTLED", confirmed.GetProperty("status").GetString());
        Assert.Equal(["CREATED", "PAYMENT", "CONFIRMED"], confirmed.GetProperty("history").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));

        // Оскарження повертає суму в залишок.
        var eveDebt = (await eve.GetFromJsonAsync<JsonElement>("/debts", Ct)).EnumerateArray().Single().GetProperty("id").GetGuid();
        var evePaid = await Json(await eve.PostAsJsonAsync($"/debts/{eveDebt}/payments", new { amount = 10 }, Ct));
        var disputed = await Json(await home.Owner.PostAsync($"/debt-payments/{evePaid.GetProperty("payments")[0].GetProperty("id").GetGuid()}/dispute", null, Ct));
        Assert.Equal((33.34m, "OPEN"), (disputed.GetProperty("remaining_amount").GetDecimal(), disputed.GetProperty("status").GetString()));

        var balances = await home.Owner.GetFromJsonAsync<JsonElement>($"/locations/{home.Location}/balances", Ct);
        var only = Assert.Single(balances.EnumerateArray());
        Assert.Equal((eveId, home.OwnerId, 33.34m), (only.GetProperty("debtor_id").GetGuid(), only.GetProperty("creditor_id").GetGuid(), only.GetProperty("amount").GetDecimal()));
        Assert.Equal(HttpStatusCode.Conflict, (await home.Owner.PatchAsJsonAsync($"/expenses/{expense.GetProperty("id").GetGuid()}", new { amount = 90 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Without_confirmation_repayment_closes_the_debt_at_once_and_mutual_debts_can_be_netted()
    {
        var home = await Household.CreateAsync(api);
        var (bob, bobId) = await home.MemberAsync(LocationRole.Member, "bob");
        await home.Owner.PatchAsJsonAsync("/me", new { require_repayment_confirmation = false }, Ct);
        await home.Owner.PostAsJsonAsync("/expenses", new { amount = 50, currency = "UAH", location_id = home.Location, split_mode = "EQUAL_ALL" }, Ct);
        await bob.PostAsJsonAsync("/expenses", new { amount = 20, currency = "UAH", location_id = home.Location, split_mode = "EQUAL_ALL" }, Ct);

        var contact = (await home.Owner.GetFromJsonAsync<JsonElement>("/contacts", Ct)).EnumerateArray().Single(c => c.GetProperty("linked_user_id").GetGuid() == bobId);
        Assert.Equal(15m, contact.GetProperty("balance")[0].GetProperty("net").GetDecimal());
        var netted = await Json(await home.Owner.PostAsJsonAsync("/debts/net", new { contact_id = contact.GetProperty("id").GetGuid(), currency = "UAH" }, Ct));
        Assert.Equal([("SETTLED", 0m), ("PARTIALLY_PAID", 15m)], netted.EnumerateArray().Select(d => (d.GetProperty("status").GetString(), d.GetProperty("remaining_amount").GetDecimal())).OrderBy(x => x.Item2));

        var open = (await bob.GetFromJsonAsync<JsonElement>("/debts?status=PARTIALLY_PAID", Ct)).EnumerateArray().Single();
        var paid = await Json(await bob.PostAsJsonAsync($"/debts/{open.GetProperty("id").GetGuid()}/payments", new { amount = 15 }, Ct));
        Assert.Equal(("SETTLED", "NOT_REQUIRED"), (paid.GetProperty("status").GetString(), paid.GetProperty("payments").EnumerateArray().Last().GetProperty("confirmation_status").GetString()));
    }

    [Fact]
    public async Task Manual_debt_with_an_unregistered_contact()
    {
        var (me, _) = await Household.UserAsync(api, "lender");
        var contact = await Json(await me.PostAsJsonAsync("/contacts", new { name = "Сусід Петро" }, Ct));
        var debt = await Json(await me.PostAsJsonAsync("/debts", new { contact_id = contact.GetProperty("id").GetGuid(), direction = "OWES_ME", amount = 500, currency = "UAH" }, Ct));
        var paid = await Json(await me.PostAsJsonAsync($"/debts/{debt.GetProperty("id").GetGuid()}/payments", new { amount = 200 }, Ct));

        Assert.Equal(("PARTIALLY_PAID", 300m), (paid.GetProperty("status").GetString(), paid.GetProperty("remaining_amount").GetDecimal()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.PostAsJsonAsync($"/debts/{debt.GetProperty("id").GetGuid()}/payments", new { amount = 301 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Debts_in_two_currencies_are_netted_at_the_rate_the_person_confirmed()
    {
        var (me, _) = await Household.UserAsync(api, "fx");
        var contact = (await Json(await me.PostAsJsonAsync("/contacts", new { name = "Андрій" }, Ct))).GetProperty("id").GetGuid();
        var mine = await Json(await me.PostAsJsonAsync("/debts", new { contact_id = contact, direction = "I_OWE", amount = 4000, currency = "UAH" }, Ct));
        await Json(await me.PostAsJsonAsync("/debts", new { contact_id = contact, direction = "OWES_ME", amount = 50, currency = "EUR" }, Ct));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.PostAsJsonAsync("/debts/net", new { contact_id = contact, currency = "UAH", their_currency = "EUR" }, Ct)).StatusCode);
        var netted = await Json(await me.PostAsJsonAsync("/debts/net", new { contact_id = contact, currency = "UAH", their_currency = "EUR", rate = 45 }, Ct));

        Assert.Equal([("EUR", "SETTLED", 0m), ("UAH", "PARTIALLY_PAID", 1750m)], netted.EnumerateArray()
            .Select(d => (d.GetProperty("currency").GetString(), d.GetProperty("status").GetString(), d.GetProperty("remaining_amount").GetDecimal())).OrderBy(x => x.Item1));
        var history = await me.GetFromJsonAsync<JsonElement>($"/debts/{mine.GetProperty("id").GetGuid()}", Ct);
        Assert.Contains(history.GetProperty("history").EnumerateArray(), e => e.GetProperty("note").GetString() == "1 EUR = 45 UAH");
    }

    [Fact]
    public async Task Buying_one_item_split_between_two_records_an_expense_and_one_debt()
    {
        var home = await Household.CreateAsync(api);
        var (bob, bobId) = await home.MemberAsync(LocationRole.Member, "bob");
        var list = (await Json(await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "Побут" }, Ct))).GetProperty("id").GetGuid();
        var item = (await Json(await bob.PostAsJsonAsync($"/shopping-lists/{list}/items",
            new { name = "Пральний порошок", estimated_price = 300, split_mode = "EQUAL_SELECTED", split_user_ids = (Guid[])[home.OwnerId, bobId] }, Ct)))[0].GetProperty("id").GetGuid();

        var bought = await Json(await home.Owner.PostAsJsonAsync($"/shopping-items/{item}/purchase", new { amount = 280.50m }, Ct));

        Assert.Equal((280.50m, "0195a000-0000-7000-8000-000000000001"), (bought.GetProperty("expense").GetProperty("amount").GetDecimal(), bought.GetProperty("expense").GetProperty("category_id").GetString()));
        var debt = (await bob.GetFromJsonAsync<JsonElement>("/debts", Ct)).EnumerateArray().Single();
        Assert.Equal(("I_OWE", 140.25m), (debt.GetProperty("direction").GetString(), debt.GetProperty("amount").GetDecimal()));
        Assert.Equal(HttpStatusCode.Conflict, (await home.Owner.PostAsync($"/shopping-items/{item}/purchase", null, Ct)).StatusCode);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public void Dispose() => api.Dispose();
}
