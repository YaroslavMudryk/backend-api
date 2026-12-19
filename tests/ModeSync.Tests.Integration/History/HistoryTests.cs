using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.History;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.History;

public sealed class HistoryTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "history_" + Guid.NewGuid().ToString("N")[..12]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Manual_power_off_and_on_appears_in_power_history_for_a_viewer_but_not_for_a_stranger()
    {
        var (owner, _) = await UserAsync("owner");
        var flat = await LocationAsync(owner, "Квартира");
        await owner.PatchAsJsonAsync($"/locations/{flat}/state", new { power_state = "OFF" }, Ct);
        await owner.PatchAsJsonAsync($"/locations/{flat}/state", new { power_state = "ON" }, Ct);
        await owner.PatchAsJsonAsync($"/locations/{flat}/state", new { power_state = "OFF" }, Ct);

        var (viewer, viewerSubject) = await UserAsync("viewer");
        await DbAsync(async db =>
        {
            var user = await db.Users.SingleAsync(u => u.Email == $"{viewerSubject}@example.com", Ct);
            db.LocationMembers.Add(new LocationMember { LocationId = flat, UserId = user.Id, Role = LocationRole.Viewer });
            await db.SaveChangesAsync(Ct);
        });

        var history = await viewer.GetFromJsonAsync<JsonElement>($"/locations/{flat}/history/power?days=7", Ct);
        Assert.Equal(2, history.GetProperty("summary").GetProperty("count").GetInt32());
        Assert.Equal(7, history.GetProperty("days").GetArrayLength());
        Assert.Equal(24, history.GetProperty("hours").GetArrayLength());
        var periods = history.GetProperty("periods");
        Assert.Equal((JsonValueKind.Null, "MANUAL"), (periods[0].GetProperty("ended_at").ValueKind, periods[0].GetProperty("source").GetString()));
        Assert.NotEqual(JsonValueKind.Null, periods[1].GetProperty("ended_at").ValueKind);

        var (stranger, _) = await UserAsync("stranger");
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/locations/{flat}/history/power", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.GetAsync($"/locations/{flat}/history/power?days=5", Ct)).StatusCode);
    }

    [Fact]
    public async Task Red_then_yellow_without_a_break_is_one_red_alert_and_a_separate_yellow_is_another()
    {
        var (owner, _) = await UserAsync("alerts");
        var flat = await LocationAsync(owner, "Квартира");
        var empty = await owner.GetFromJsonAsync<JsonElement>($"/locations/{flat}/history/alerts", Ct);
        Assert.False(empty.GetProperty("region_set").GetBoolean());

        var now = DateTimeOffset.UtcNow;
        await DbAsync(async db =>
        {
            await db.Locations.Where(l => l.Id == flat).ExecuteUpdateAsync(s => s.SetProperty(l => l.RegionId, "27"), Ct);
            db.AirAlertPeriods.AddRange(
                new AirAlertPeriod { RegionUid = 27, Level = AlertState.AirAlert, StartedAt = now.AddHours(-5), EndedAt = now.AddHours(-4) },
                new AirAlertPeriod { RegionUid = 27, Level = AlertState.YellowAlert, StartedAt = now.AddHours(-4), EndedAt = now.AddHours(-3) },
                new AirAlertPeriod { RegionUid = 27, Level = AlertState.YellowAlert, StartedAt = now.AddHours(-1), EndedAt = now.AddMinutes(-30) },
                new AirAlertPeriod { RegionUid = 14, Level = AlertState.AirAlert, StartedAt = now.AddHours(-1), EndedAt = null });
            await db.SaveChangesAsync(Ct);
        });

        var history = await owner.GetFromJsonAsync<JsonElement>($"/locations/{flat}/history/alerts?days=7", Ct);
        var summary = history.GetProperty("summary");
        Assert.Equal((2, 150), (summary.GetProperty("count").GetInt32(), summary.GetProperty("minutes").GetInt32()));
        Assert.Equal((1, 1), (history.GetProperty("red_count").GetInt32(), history.GetProperty("yellow_count").GetInt32()));
        Assert.Equal(["YELLOW_ALERT", "AIR_ALERT"], history.GetProperty("periods").EnumerateArray().Select(p => p.GetProperty("level").GetString()));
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
