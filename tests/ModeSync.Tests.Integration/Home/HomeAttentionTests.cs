using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Home;

/// <summary>«Потребує уваги» (P4–P5), хронологія дня, порядок блоків і дублювання справи.</summary>
public sealed class HomeAttentionTests(Containers containers) : IDisposable
{
    private const string Groceries = "0195a000-0000-7000-8000-000000000001";
    private static readonly string[] OneBlock = ["ATTENTION"];
    private static readonly string[] HomeGroup = ["HOME"];
    private static readonly string[] Steps = ["Пил", "Підлога"];

    private readonly ApiFactory api = new(containers, "attention_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => api.Dispose();

    [Fact]
    public async Task Attention_lists_shared_and_money_items_until_they_are_handled()
    {
        var home = await Household.CreateAsync(api);
        var (member, memberId) = await home.MemberAsync(LocationRole.Member);
        var soon = DateTimeOffset.UtcNow.AddMinutes(5);

        var poll = await Json(await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/polls",
            new { question = "Піца чи суші?", options = (string[])["Піца", "Суші"], closes_at = soon }, Ct));
        var notice = await Json(await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { title = "Вода", body = "Не буде води", is_important = true }, Ct));
        await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "На вечір", currency = "UAH", due_preset = "CUSTOM", due_at = soon }, Ct);
        await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "Колись", currency = "UAH" }, Ct);

        var contact = await Json(await member.PostAsJsonAsync("/contacts", new { name = "Сусід" }, Ct));
        await member.PostAsJsonAsync("/debts", new { contact_id = contact.GetProperty("id").GetGuid(), direction = "I_OWE", amount = 200, currency = "UAH", due_at = DateTimeOffset.UtcNow.AddDays(2) }, Ct);
        await member.PostAsJsonAsync("/budgets", new { category_id = Groceries, amount = 1000, currency = "UAH" }, Ct);
        await member.PostAsJsonAsync("/expenses", new { amount = 900, currency = "UAH", category_id = Groceries, spent_at = DateOnly.FromDateTime(DateTime.UtcNow) }, Ct);

        var attention = (await member.GetFromJsonAsync<JsonElement>("/home", Ct)).GetProperty("attention").EnumerateArray()
            .Select(i => (i.GetProperty("kind").GetString(), i.GetProperty("reason").GetString(), i.GetProperty("priority_class").GetString())).ToList();
        Assert.Equal(
            [("POLL", "poll_closes_today", "P4"), ("ANNOUNCEMENT", "important_announcement", "P4"), ("SHOPPING", "shopping_soon", "P4"), ("DEBT", "debt_due_soon", "P5"), ("BUDGET", "budget_warning", "P5")],
            attention);

        // Проголосував і прочитав — зникло; автор оголошення його в «Потребує уваги» не бачить.
        await member.PutAsJsonAsync($"/polls/{poll.GetProperty("id").GetGuid()}/vote", new { option_ids = new[] { poll.GetProperty("options")[0].GetProperty("id").GetGuid() } }, Ct);
        await member.PostAsync($"/announcements/{notice.GetProperty("id").GetGuid()}/read", null, Ct);
        var after = (await member.GetFromJsonAsync<JsonElement>("/home", Ct)).GetProperty("attention").EnumerateArray().Select(i => i.GetProperty("kind").GetString()).ToList();
        Assert.Equal(["SHOPPING", "DEBT", "BUDGET"], after);
        var owner = (await home.Owner.GetFromJsonAsync<JsonElement>("/home", Ct)).GetProperty("attention").EnumerateArray().Select(i => i.GetProperty("kind").GetString()).ToList();
        Assert.DoesNotContain("ANNOUNCEMENT", owner);
        Assert.NotEqual(Guid.Empty, memberId);
    }

    [Fact]
    public async Task Timeline_shows_events_timed_tasks_and_outages_of_every_followed_location()
    {
        var home = await Household.CreateAsync(api);
        var dacha = (await Json(await home.Owner.PostAsJsonAsync("/locations", new { name = "Дача", template = "EMPTY" }, Ct))).GetProperty("id").GetGuid();
        var source = await Json(await home.Owner.PostAsJsonAsync("/power-sources", new { type = "MANUAL_SCHEDULE", name = "Графік" }, Ct));
        await home.Owner.PutAsJsonAsync($"/locations/{dacha}/power", new { power_source_id = source.GetProperty("id").GetGuid() }, Ct);
        Assert.Equal(HttpStatusCode.OK, (await home.Owner.PostAsJsonAsync($"/locations/{dacha}/power-schedule", new { intervals = new[] { new { start = "00:00", end = "00:30" } } }, Ct)).StatusCode);
        await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Забрати посилку", due_preset = "TODAY", due_time = "23:59" }, Ct);
        await home.Owner.PostAsJsonAsync("/events", new { title = "Лікар", location_id = home.Location, starts_at = DateTimeOffset.UtcNow.AddMinutes(1), ends_at = DateTimeOffset.UtcNow.AddMinutes(30) }, Ct);

        var timeline = (await home.Owner.GetFromJsonAsync<JsonElement>("/home", Ct)).GetProperty("timeline").EnumerateArray().ToList();

        var outage = Assert.Single(timeline, i => i.GetProperty("kind").GetString() == "OUTAGE");
        Assert.Equal(dacha, outage.GetProperty("location_id").GetGuid());
        Assert.Contains(timeline, i => i.GetProperty("kind").GetString() == "TASK" && i.GetProperty("title").GetString() == "Забрати посилку");
        Assert.Contains(timeline, i => i.GetProperty("kind").GetString() == "EVENT" && i.GetProperty("title").GetString() == "Лікар");
    }

    [Fact]
    public async Task Block_order_is_saved_validated_and_reset_with_the_home_group()
    {
        var home = await Household.CreateAsync(api);
        string[] order = ["ATTENTION", "WEATHER_RATES", "OTHER_LOCATIONS"];

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await home.Owner.PatchAsJsonAsync("/me", new { home_layout = OneBlock }, Ct)).StatusCode);
        (await home.Owner.PatchAsJsonAsync("/me", new { home_layout = order }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(order, Layout(await home.Owner.GetFromJsonAsync<JsonElement>("/home", Ct)));

        var reset = await Json(await home.Owner.PostAsJsonAsync("/me/settings/reset", new { groups = HomeGroup }, Ct));
        Assert.Equal(["WEATHER_RATES", "OTHER_LOCATIONS", "ATTENTION"], reset.GetProperty("home_layout").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public async Task Duplicate_copies_a_task_with_its_steps_and_assignees()
    {
        var home = await Household.CreateAsync(api);
        var (_, memberId) = await home.MemberAsync(LocationRole.Member);
        var task = await Json(await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Прибрати", due_preset = "TOMORROW", steps = Steps }, Ct));
        var id = task.GetProperty("id").GetGuid();
        (await home.Owner.PatchAsJsonAsync($"/tasks/{id}/assign", new { assignee_mode = "USERS", user_ids = new[] { memberId } }, Ct)).EnsureSuccessStatusCode();

        var copy = await Json(await home.Owner.PostAsync($"/tasks/{id}/duplicate", null, Ct));

        Assert.NotEqual(id, copy.GetProperty("id").GetGuid());
        Assert.Equal(("Прибрати", task.GetProperty("due_at").GetDateTimeOffset()), (copy.GetProperty("title").GetString(), copy.GetProperty("due_at").GetDateTimeOffset()));
        Assert.Equal(["Пил", "Підлога"], copy.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("title").GetString()));
        Assert.Equal([memberId], copy.GetProperty("assignees").EnumerateArray().Select(a => a.GetProperty("user_id").GetGuid()));
    }

    private static IEnumerable<string?> Layout(JsonElement home) => home.GetProperty("layout").EnumerateArray().Select(x => x.GetString());

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }
}
