using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Home;

/// <summary>Тест p95 міряє час відповіді, тож клас іде без паралельних сусідів: під навантаженням усього набору заміри шумлять.</summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class RunsAlone;

[Collection(typeof(RunsAlone))]
public sealed class HomeTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "home_" + Guid.NewGuid().ToString("N")[..12])
    {
        Settings = { ["RateLimits:Policies:global:Rules:0:Limit"] = "1000", ["RateLimits:Policies:global:Rules:0:Burst"] = "1000" },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Alert_in_a_location_puts_p0_on_top()
    {
        var (me, _) = await UserAsync("alert");
        var flat = await LocationAsync(me, "Квартира");
        var parents = await LocationAsync(me, "Батьки");
        await DbAsync(db => db.Locations.Where(l => l.Id == parents).ExecuteUpdateAsync(s => s
            .SetProperty(l => l.CurrentAlertState, AlertState.AirAlert).SetProperty(l => l.AlertStateChangedAt, DateTimeOffset.UtcNow), Ct));

        var home = await me.GetFromJsonAsync<JsonElement>("/home", Ct);

        var safety = home.GetProperty("safety")[0];
        Assert.Equal(("AIR_ALERT", "P0", parents), (safety.GetProperty("kind").GetString(), safety.GetProperty("priority_class").GetString(), safety.GetProperty("location_id").GetGuid()));
        Assert.Equal(flat, home.GetProperty("active_location_id").GetGuid());
        Assert.Equal("P0", home.GetProperty("other_locations")[0].GetProperty("priority_class").GetString());
        Assert.True(home.GetProperty("badge").GetInt32() >= 1);
    }

    [Fact]
    public async Task Muted_location_gives_no_p0_banner_but_is_in_all_locations()
    {
        var (me, _) = await UserAsync("muted");
        await LocationAsync(me, "Квартира");
        var office = await LocationAsync(me, "Офіс");
        await me.PatchAsJsonAsync($"/locations/{office}/my-settings", new { home_mode = "MUTED" }, Ct);
        await DbAsync(db => db.Locations.Where(l => l.Id == office).ExecuteUpdateAsync(s => s.SetProperty(l => l.CurrentAlertState, AlertState.AirAlert), Ct));

        var active = await me.GetFromJsonAsync<JsonElement>("/home", Ct);
        var all = await me.GetFromJsonAsync<JsonElement>("/home?mode=all", Ct);

        Assert.Empty(active.GetProperty("safety").EnumerateArray());
        Assert.Empty(active.GetProperty("other_locations").EnumerateArray());
        var card = all.GetProperty("locations").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == office);
        Assert.Equal(("AIR_ALERT", "MUTED"), (card.GetProperty("alert_state").GetString(), card.GetProperty("home_mode").GetString()));
    }

    [Fact]
    public async Task Data_status_tells_not_configured_from_loading_and_ready()
    {
        var (me, _) = await UserAsync("status");
        var flat = await LocationAsync(me, "Квартира");
        var home = await me.GetFromJsonAsync<JsonElement>("/home", Ct);
        var card = home.GetProperty("active");
        Assert.Equal(("NOT_CONFIGURED", "NOT_CONFIGURED", "NOT_CONFIGURED"),
            (card.GetProperty("power_status").GetString(), card.GetProperty("alert_status").GetString(), home.GetProperty("weather_status").GetString()));

        await DbAsync(db => db.Locations.Where(l => l.Id == flat).ExecuteUpdateAsync(s => s.SetProperty(l => l.RegionId, "27"), Ct));
        home = await me.GetFromJsonAsync<JsonElement>("/home", Ct);
        Assert.Equal("LOADING", home.GetProperty("active").GetProperty("alert_status").GetString());

        await DbAsync(async db =>
        {
            db.AirAlertRegions.Add(new AirAlertRegion { Uid = 27, State = AlertState.Clear, NotifiedState = AlertState.Clear, ChangedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        });
        home = await me.GetFromJsonAsync<JsonElement>("/home", Ct);
        Assert.Equal("READY", home.GetProperty("active").GetProperty("alert_status").GetString());
    }

    [Fact]
    public async Task Tasks_that_need_power_move_to_unavailable_without_power()
    {
        var (me, _) = await UserAsync("power");
        var flat = await LocationAsync(me, "Квартира");
        await me.PostAsJsonAsync("/tasks", new { location_id = flat, title = "Прати", due_preset = "TODAY", requires_power = true }, Ct);
        await me.PostAsJsonAsync("/tasks", new { location_id = flat, title = "Полити квіти", due_preset = "TODAY" }, Ct);
        await me.PatchAsJsonAsync($"/locations/{flat}/state", new { power_state = "OFF" }, Ct);

        var home = await me.GetFromJsonAsync<JsonElement>("/home", Ct);

        Assert.Equal(["Полити квіти"], home.GetProperty("my_tasks").EnumerateArray().Select(t => t.GetProperty("task").GetProperty("title").GetString()));
        var unavailable = home.GetProperty("unavailable_now")[0];
        Assert.Equal(("Прати", "requires_power"), (unavailable.GetProperty("task").GetProperty("title").GetString(), unavailable.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task Home_for_four_locations_answers_under_200_ms_p95()
    {
        var (me, _) = await UserAsync("load");
        foreach (var name in (string[])["Квартира", "Батьки", "Дача", "Офіс"])
        {
            var id = await LocationAsync(me, name);
            for (var i = 0; i < 5; i++)
            {
                await me.PostAsJsonAsync("/tasks", new { location_id = id, title = $"Справа {i}", due_preset = "TODAY" }, Ct);
            }
        }

        for (var i = 0; i < 5; i++)
        {
            await me.GetAsync("/home", Ct);
        }

        var times = new List<double>();
        for (var i = 0; i < 40; i++)
        {
            var watch = Stopwatch.StartNew();
            var response = await me.GetAsync(i % 2 == 0 ? "/home" : "/home?mode=all", Ct);
            times.Add(watch.Elapsed.TotalMilliseconds);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var p95 = times.Order().ElementAt((int)Math.Ceiling(times.Count * 0.95) - 1);
        Assert.True(p95 < 200, $"p95 = {p95:F0} ms");
    }

    public void Dispose() => api.Dispose();

    private async Task<(HttpClient Client, string Subject)> UserAsync(string name)
    {
        var subject = name + Guid.NewGuid().ToString("N")[..6];
        return (api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com")), subject);
    }

    private static async Task<Guid> LocationAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/locations", new { name, template = "EMPTY" }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task DbAsync(Func<ModeSyncDbContext, Task> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }
}
