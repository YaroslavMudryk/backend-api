using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Power;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Api;
using ModeSync.Tests.Integration.Jobs;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Tests.Integration.Power;

public sealed class CustomSourceTests(Containers containers)
{
    private const string GoodPage = """<table><tr class="q"><td class="n">1</td><td class="h">00:00-24:00</td></tr></table>""";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Manual_state_wins_until_its_time_then_schedule_returns()
    {
        using var api = new ApiFactory(containers, "power_manual");
        var client = api.CreateClient();
        var subject = Guid.NewGuid().ToString("N");
        client = client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));
        var location = await (await client.PostAsJsonAsync("/locations", new { name = "Дача" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = location.GetProperty("id").GetGuid();
        var source = await (await client.PostAsJsonAsync("/power-sources", new { type = "MANUAL_SCHEDULE", name = "Графік з вайбера" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        // Без джерела ручний графік вводити нікуди.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/locations/{id}/power-schedule", new { intervals = new[] { new { start = "00:00", end = "24:00" } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/locations/{id}/power", new { power_source_id = source.GetProperty("id").GetGuid() }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/locations/{id}/power-schedule", new { intervals = new[] { new { start = "00:00", end = "24:00" } } }, Ct)).StatusCode);
        Assert.Equal("OFF", await StateAsync(client, id));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PatchAsJsonAsync($"/locations/{id}/state", new { power_state = "ON" }, Ct)).StatusCode);
        var manual = await client.PatchAsJsonAsync($"/locations/{id}/state", new { power_state = "ON", until = DateTimeOffset.UtcNow.AddHours(1) }, Ct);
        Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
        await TickAsync(api);
        Assert.Equal("ON", await StateAsync(client, id));

        // Час ручного стану минув — знову за графіком.
        await DbAsync(api, db => db.Locations.Where(l => l.Id == id).ExecuteUpdateAsync(s => s.SetProperty(l => l.PowerStateManualUntil, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        await TickAsync(api);
        Assert.Equal("OFF", await StateAsync(client, id));
        Assert.Null(await DbAsync(api, db => db.Locations.Where(l => l.Id == id).Select(l => l.PowerStateManualUntil).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Source_down_for_half_an_hour_switches_location_to_manual_and_back()
    {
        using var api = new ApiFactory(containers, "power_fallback");
        var client = api.CreateClient();
        var subject = Guid.NewGuid().ToString("N");
        client = client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));
        var id = (await (await client.PostAsJsonAsync("/locations", new { name = "Дача" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var source = (await (await client.PostAsJsonAsync("/power-sources", new { type = "MANUAL_SCHEDULE", name = "Графік" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("id").GetGuid();
        await client.PutAsJsonAsync($"/locations/{id}/power", new { power_source_id = source }, Ct);
        await client.PostAsJsonAsync($"/locations/{id}/power-schedule", new { intervals = new[] { new { start = "00:00", end = "24:00" } } }, Ct);
        Assert.Equal("OFF", await StateAsync(client, id));

        // Помилка лише 10 хв — ще за графіком.
        await SourceAsync(api, source, "HTTP 500", DateTimeOffset.UtcNow.AddMinutes(-10));
        await TickAsync(api);
        Assert.False(await UnavailableAsync(client, id));

        await SourceAsync(api, source, "HTTP 500", DateTimeOffset.UtcNow.AddMinutes(-31));
        await TickAsync(api);
        Assert.True(await UnavailableAsync(client, id));
        Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/locations/{id}/state", new { power_state = "ON" }, Ct)).StatusCode);
        await TickAsync(api);
        Assert.Equal("ON", await StateAsync(client, id));

        // Джерело ожило — знову за графіком.
        await SourceAsync(api, source, null, DateTimeOffset.UtcNow);
        await TickAsync(api);
        Assert.False(await UnavailableAsync(client, id));
        Assert.Equal("OFF", await StateAsync(client, id));
    }

    [Fact]
    public async Task Alert_regions_cover_oblasts_raions_and_hromadas()
    {
        using var api = new ApiFactory(containers, "alert_regions");
        var client = api.CreateClient();
        var subject = Guid.NewGuid().ToString("N");
        client = client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));

        var top = await client.GetFromJsonAsync<JsonElement[]>("/alerts/regions", Ct);
        Assert.Equal(27, top!.Length);
        var raions = await client.GetFromJsonAsync<JsonElement[]>("/alerts/regions?parent_uid=8", Ct);
        Assert.Equal(["Володимирський район", "Камінь-Каширський район", "Ковельський район", "Луцький район"], raions!.Select(r => r.GetProperty("name").GetString()));
        var found = await client.GetFromJsonAsync<JsonElement[]>("/alerts/regions?q=Луцька", Ct);
        Assert.Contains(found!, r => r.GetProperty("kind").GetString() == "HROMADA"
            && r.GetProperty("path").GetString()!.EndsWith("Луцький район, Волинська область", StringComparison.Ordinal));
        Assert.Equal(1622, AlertsCount());
    }

    private static int AlertsCount() => ModeSync.Api.Alerts.AlertEndpoints.All.Count;

    private static Task SourceAsync(ApiFactory api, Guid id, string? error, DateTimeOffset lastSuccess) => DbAsync(api, db =>
        db.PowerSources.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastError, error).SetProperty(x => x.LastSuccessAt, lastSuccess), Ct));

    private static async Task<bool> UnavailableAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<JsonElement>($"/locations/{id}", Ct)).GetProperty("power_schedule_unavailable").GetBoolean();

    [Fact]
    public async Task Broken_page_does_not_stop_other_sources_and_shows_in_job_log()
    {
        using var pages = new PageHandler(request => request.RequestUri!.Host == "good.example"
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(GoodPage, Encoding.UTF8, "text/html") }
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await using var node = await JobNode.StartAsync(
            containers,
            "power_custom_" + Guid.NewGuid().ToString("N")[..12],
            services: s => s.AddHttpClient(CustomSourceSync.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => pages));
        var (good, bad) = await node.DbAsync(async db =>
        {
            var good = Page(db, "https://good.example/power");
            var bad = Page(db, "https://bad.example/power");
            db.Locations.AddRange(
                new Location { Name = "А", PowerSourceId = good.Id, PowerGroup = "1" },
                new Location { Name = "Б", PowerSourceId = bad.Id, PowerGroup = "1" });
            await db.SaveChangesAsync(Ct);
            return (good.Id, bad.Id);
        });

        await node.TriggerAsync(nameof(CustomPowerSourceSyncJob));
        var run = (await node.WaitForRunsAsync(nameof(CustomPowerSourceSyncJob))).Single();

        Assert.Equal(JobRunStatus.SucceededWithWarnings, run.Status);
        Assert.Equal((1, 1), (run.ItemsSucceeded, run.ItemsFailed));
        Assert.Equal(1, await node.DbAsync(db => db.PowerScheduleDays.CountAsync(d => d.PowerSourceId == good, Ct)));
        var failed = await node.DbAsync(db => db.PowerSources.SingleAsync(s => s.Id == bad, Ct));
        Assert.Equal(1, failed.ConsecutiveFailures);
        Assert.Contains("500", failed.LastError, StringComparison.Ordinal);
        Assert.Contains(await node.DbAsync(db => db.JobRunLogEntries.Where(e => e.JobRunId == run.Id).Select(e => e.Message).ToListAsync(Ct)),
            m => m.Contains("bad.example", StringComparison.Ordinal) || m.Contains("500", StringComparison.Ordinal));
    }

    private static PowerSource Page(Infrastructure.Persistence.ModeSyncDbContext db, string url) => db.PowerSources.Add(new PowerSource
    {
        Type = PowerSourceType.CustomPage,
        Name = url,
        Config = JsonSerializer.Serialize(new { url, format = "HTML", selectors = new { row = "tr.q", group = "td.n", intervals = "td.h" } }),
    }).Entity;

    private static async Task<string?> StateAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<JsonElement>($"/locations/{id}", Ct)).GetProperty("power_state").GetString();

    private static Task TickAsync(ApiFactory api) => DbAsync(api, async db =>
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PowerScheduleSync>().TickAsync(Ct);
    });

    private static async Task<T> DbAsync<T>(ApiFactory api, Func<Infrastructure.Persistence.ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<Infrastructure.Persistence.ModeSyncDbContext>());
    }

    private sealed class PageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
