using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Power;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Jobs;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Tests.Integration.Power;

public sealed class PowerSyncTests(Containers containers) : IDisposable
{
    private readonly FakeAlertsEnergy fake = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Changed_last_updated_loads_schedule_once_and_unchanged_does_not()
    {
        await using var node = await StartAsync();
        await LocationWithSourceAsync(node);

        await node.TriggerAsync(nameof(PowerChangeCheckJob));
        await node.WaitForRunsAsync(nameof(PowerChangeCheckJob));
        await node.TriggerAsync(nameof(PowerChangeCheckJob));
        var runs = await node.WaitForRunsAsync(nameof(PowerChangeCheckJob), 2);

        Assert.Equal(2, fake.CallsTo("last-updated"));
        Assert.Equal(1, fake.CallsTo("/shutdowns"));
        Assert.All(runs, r => Assert.Equal(JobRunStatus.Succeeded, r.Status));
        Assert.Equal(2, System.Text.Json.JsonElement.Parse(runs[0].Metrics!).GetProperty("alerts_energy_requests").GetInt64());
        Assert.Equal(1, await node.DbAsync(db => db.PowerScheduleDays.CountAsync(d => d.PowerGroup == "1.1" && d.Status == "ScheduleApplies", Ct)));
        Assert.Equal(0, await node.DbAsync(db => db.PowerScheduleChanges.CountAsync(Ct)));
        Assert.All(fake.Authorization, a => Assert.Equal("Bearer secret-test-token", a));
        Assert.DoesNotContain(node.Logs.Events, e => e.RenderMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("secret-test-token", StringComparison.Ordinal));

        // Новий графік: подія з diff, і локація отримує стан за ним.
        fake.LastUpdated = "2026-12-16T12:00:00.000Z";
        fake.Today = FakeAlertsEnergy.Hours((10, 1), (14, 1));
        await node.DbAsync(db => db.PowerSources.ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSyncedAt, DateTimeOffset.UtcNow.AddHours(-1)), Ct));
        await node.TriggerAsync(nameof(PowerChangeCheckJob));
        await node.WaitForRunsAsync(nameof(PowerChangeCheckJob), 3);
        var change = await node.DbAsync(db => db.PowerScheduleChanges.SingleAsync(Ct));
        Assert.Equal([new OutageInterval(14 * 60, 15 * 60, OutageKind.Definite)], change.Added);
        Assert.Equal([new OutageInterval(11 * 60, 12 * 60, OutageKind.Definite)], change.Removed);
    }

    [Fact]
    public async Task Rate_limit_warns_pauses_and_retries_in_next_window()
    {
        await using var node = await StartAsync();
        await LocationWithSourceAsync(node);
        fake.Next429 = "rate_limit";

        await node.TriggerAsync(nameof(PowerChangeCheckJob));
        var first = (await node.WaitForRunsAsync(nameof(PowerChangeCheckJob))).Single();
        Assert.Equal(JobRunStatus.SucceededWithWarnings, first.Status);
        Assert.Equal(1, System.Text.Json.JsonElement.Parse(first.Metrics!).GetProperty("rate_limited").GetInt64());
        var state = await node.DbAsync(db => db.Integrations.SingleAsync(i => i.Key == ModeSync.Domain.Integrations.Integration.AlertsEnergy, Ct));
        Assert.True(state.PausedUntil > DateTimeOffset.UtcNow.AddSeconds(30));

        // Під час паузи запитів немає.
        await node.TriggerAsync(nameof(PowerChangeCheckJob));
        await node.WaitForRunsAsync(nameof(PowerChangeCheckJob), 2);
        Assert.Equal(1, fake.CallsTo("last-updated"));

        // Наступне вікно після паузи: перевірка й завантаження проходять.
        await node.DbAsync(db => db.Integrations.ExecuteUpdateAsync(s => s.SetProperty(i => i.PausedUntil, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        await node.TriggerAsync(nameof(PowerChangeCheckJob));
        var third = (await node.WaitForRunsAsync(nameof(PowerChangeCheckJob), 3)).Last();
        Assert.Equal(JobRunStatus.Succeeded, third.Status);
        Assert.Equal(2, fake.CallsTo("last-updated"));
        Assert.Equal(1, fake.CallsTo("/shutdowns"));
    }

    [Fact]
    public async Task Forbidden_answer_warns_admins_that_the_plan_is_needed_once_a_day()
    {
        await using var node = await StartAsync();
        await using var scope = node.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<AlertsEnergyClient>();

        fake.Next403 = true;
        Assert.Equal(AeOutcome.Failed, (await client.LastUpdatedAsync(Ct)).Outcome);
        fake.Next403 = true;
        await client.LastUpdatedAsync(Ct);

        var incident = Assert.Single(await node.DbAsync(db => db.IntegrationIncidents.ToListAsync(Ct)));
        Assert.Equal(ModeSync.Domain.Integrations.Integration.AlertsEnergy, incident.IntegrationKey);
        Assert.StartsWith(AlertsEnergyClient.PlanRequired, incident.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Budget_is_never_exceeded_and_keeps_setup_reserve()
    {
        await using var node = await StartAsync(new() { ["Integrations:AlertsEnergy:DailyLimit"] = "5", ["Integrations:AlertsEnergy:SetupReserve"] = "2" });
        await using var scope = node.Services.CreateAsyncScope();
        var client = scope.ServiceProvider.GetRequiredService<AlertsEnergyClient>();

        var checks = new List<AeOutcome>();
        for (var i = 0; i < 6; i++)
        {
            checks.Add((await client.LastUpdatedAsync(Ct)).Outcome);
        }

        var setup = new List<AeOutcome>();
        for (var i = 0; i < 4; i++)
        {
            setup.Add((await client.SearchSettlementsAsync("львів", Ct)).Outcome);
        }

        Assert.Equal([AeOutcome.Ok, AeOutcome.Ok, AeOutcome.Ok, AeOutcome.OverBudget, AeOutcome.OverBudget, AeOutcome.OverBudget], checks);
        Assert.Equal([AeOutcome.Ok, AeOutcome.Ok, AeOutcome.OverBudget, AeOutcome.OverBudget], setup);
        Assert.Equal(5, fake.Calls.Values.Sum());
        Assert.Equal(5, await client.UsedTodayAsync(Ct));
    }

    public void Dispose() => fake.Dispose();

    private Task<JobNode> StartAsync(Dictionary<string, string?>? settings = null) => JobNode.StartAsync(
        containers,
        "power_" + Guid.NewGuid().ToString("N")[..12],
        settings: new(FakeAlertsEnergy.Settings.Concat(settings ?? [])),
        services: fake.Register);

    private static Task<Location> LocationWithSourceAsync(JobNode node) => node.DbAsync(async db =>
    {
        var source = db.PowerSources.Add(new PowerSource { Type = PowerSourceType.AlertsEnergy, Name = "alerts.energy: Львів", Katottg = FakeAlertsEnergy.Lviv }).Entity;
        var location = db.Locations.Add(new Location { Name = "Квартира", PowerSourceId = source.Id, PowerGroup = "1.1", PowerInitiator = "lvivoblenergo" }).Entity;
        await db.SaveChangesAsync(Ct);
        return location;
    });
}
