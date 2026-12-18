using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Power;

public sealed class PowerApiTests : IDisposable
{
    private readonly FakeAlertsEnergy fake = new();
    private readonly Containers containers;
    private readonly ApiFactory api;

    public PowerApiTests(Containers containers)
    {
        this.containers = containers;
        api = new(containers, "power_api") { Settings = new(FakeAlertsEnergy.Settings), TestServices = fake.Register };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Location_is_set_up_from_settlement_search_and_queue_with_attribution()
    {
        var client = await UserAsync();
        var found = await client.GetFromJsonAsync<JsonElement>("/power/settlements?q=Львів", Ct);
        await client.GetFromJsonAsync<JsonElement>("/power/settlements?q=львів", Ct);
        Assert.Equal(FakeAlertsEnergy.Lviv, found[0].GetProperty("katottg").GetString());
        Assert.Equal("Львівська область", found[0].GetProperty("region").GetString());
        Assert.Equal(1, fake.CallsTo("settlement-search"));

        var queues = await client.GetFromJsonAsync<JsonElement>($"/power/territories/{FakeAlertsEnergy.Lviv}/queues", Ct);
        Assert.Equal(["1.1", "1.2"], queues.EnumerateArray().Select(q => q.GetProperty("queue").GetString()));

        var location = await (await client.PostAsJsonAsync("/locations", new { name = "Квартира" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = location.GetProperty("id").GetGuid();
        var unknown = await client.PutAsJsonAsync($"/locations/{id}/power", new { katottg = FakeAlertsEnergy.Lviv, group = "9.9" }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);

        var set = await client.PutAsJsonAsync($"/locations/{id}/power", new { katottg = FakeAlertsEnergy.Lviv, group = "1.1" }, Ct);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(1, fake.CallsTo("/shutdowns"));

        var schedule = await client.GetFromJsonAsync<JsonElement>($"/locations/{id}/power-schedule?date={fake.TodayDate}", Ct);
        Assert.Equal("1.1", schedule.GetProperty("group").GetString());
        Assert.Equal("lvivoblenergo", schedule.GetProperty("initiator").GetString());
        Assert.Equal(600, schedule.GetProperty("intervals")[0].GetProperty("start").GetInt32());
        Assert.Equal("Alerts Energy", schedule.GetProperty("attribution").GetProperty("name").GetString());
        Assert.DoesNotContain("secret-test-token", await (await client.GetAsync($"/locations/{id}/power-schedule", Ct)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settlement_without_own_schedule_takes_the_queues_of_its_oblast()
    {
        var client = await UserAsync();
        var found = await client.GetFromJsonAsync<JsonElement>("/power/settlements?q=балаклія", Ct);
        Assert.Equal(FakeAlertsEnergy.Balakliia, found[0].GetProperty("katottg").GetString());

        var queues = await client.GetFromJsonAsync<JsonElement>($"/power/territories/{FakeAlertsEnergy.Balakliia}/queues", Ct);
        Assert.Equal(["1.1", "1.2"], queues.EnumerateArray().Select(q => q.GetProperty("queue").GetString()));
        Assert.Equal(4, fake.CallsTo("/shutdowns")); // місто, громада, район — порожні, область — з чергами

        var location = await (await client.PostAsJsonAsync("/locations", new { name = "Дача" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = location.GetProperty("id").GetGuid();
        var set = await client.PutAsJsonAsync($"/locations/{id}/power", new { katottg = FakeAlertsEnergy.Balakliia, group = "1.1" }, Ct);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal(4, fake.CallsTo("/shutdowns"));

        var schedule = await client.GetFromJsonAsync<JsonElement>($"/locations/{id}/power-schedule?date={fake.TodayDate}", Ct);
        Assert.Equal("1.1", schedule.GetProperty("group").GetString());
        Assert.Equal("alerts.energy: Харківська", schedule.GetProperty("source_name").GetString());
        Assert.Equal(600, schedule.GetProperty("intervals")[0].GetProperty("start").GetInt32());
    }

    [Fact]
    public async Task Search_without_token_answers_503()
    {
        using var off = new ApiFactory(containers, "power_api_off") { TestServices = fake.Register };
        var client = off.CreateClient();
        var subject = Guid.NewGuid().ToString("N");
        client = client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));

        var response = await client.GetAsync("/power/settlements?q=київ", Ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("power_provider_unavailable", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());
        Assert.Empty(fake.Calls);
    }

    private async Task<HttpClient> UserAsync()
    {
        var subject = Guid.NewGuid().ToString("N");
        var client = api.CreateClient();
        return client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));
    }

    public void Dispose()
    {
        api.Dispose();
        fake.Dispose();
    }
}
