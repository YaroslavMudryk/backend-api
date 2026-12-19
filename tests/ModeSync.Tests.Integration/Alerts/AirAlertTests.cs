using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Alerts;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Jobs;

namespace ModeSync.Tests.Integration.Alerts;

public sealed class AirAlertTests(Containers containers) : IDisposable
{
    private const int Lviv = 27;

    private readonly FakeAlerts fake = new();
    private readonly MovableTime time = new();
    private readonly string database = "alerts_" + Guid.NewGuid().ToString("N")[..12];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Status_change_updates_locations_and_gives_exactly_one_event()
    {
        await using var node = await StartAsync();
        var location = await LocationAsync(node);

        await PollAsync(node);
        fake.Set(Lviv, 'A');
        var poll = await PollAsync(node);
        await PollAsync(node);

        Assert.Equal(1, poll.LocationsUpdated);
        Assert.Equal(AlertState.AirAlert, await node.DbAsync(db => db.Locations.Where(l => l.Id == location).Select(l => l.CurrentAlertState).SingleAsync(Ct)));
        Assert.Equal([AlertState.AirAlert], await node.DbAsync(db => db.AirAlertEvents.Select(e => e.Kind).ToListAsync(Ct)));
        Assert.Equal("Bearer alerts-token", fake.Authorization);
    }

    [Fact]
    public async Task Yellow_level_is_shown_and_ending_it_triggers_alert_ended_reminders()
    {
        await using var node = await StartAsync();
        var location = await LocationAsync(node);
        await PollAsync(node);

        fake.Set(Lviv, 'Y');
        await PollAsync(node);
        Assert.Equal(AlertState.YellowAlert, await node.DbAsync(db => db.Locations.Where(l => l.Id == location).Select(l => l.CurrentAlertState).SingleAsync(Ct)));

        fake.Set(Lviv, 'R');
        await PollAsync(node);
        Assert.Equal(AlertState.AirAlert, await node.DbAsync(db => db.Locations.Where(l => l.Id == location).Select(l => l.CurrentAlertState).SingleAsync(Ct)));
        Assert.Equal([AlertState.YellowAlert, AlertState.AirAlert],
            await node.DbAsync(db => db.AirAlertEvents.OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).Select(e => e.Kind).ToListAsync(Ct)));

        fake.Set(Lviv, 'N');
        await PollAsync(node);
        var periods = await node.DbAsync(db => db.AirAlertPeriods.Where(p => p.RegionUid == Lviv).OrderBy(p => p.StartedAt).ThenBy(p => p.Id).ToListAsync(Ct));
        Assert.Equal([AlertState.YellowAlert, AlertState.AirAlert], periods.Select(p => p.Level));
        Assert.All(periods, p => Assert.NotNull(p.EndedAt));
    }

    [Fact]
    public async Task Alert_in_the_region_of_two_locations_gives_their_member_one_notification()
    {
        await using var node = await StartAsync();
        var first = await LocationAsync(node);
        var second = await LocationAsync(node, "Дача");
        var user = await node.DbAsync(async db =>
        {
            var u = db.Users.Add(new ModeSync.Domain.Users.User { Email = $"{Guid.NewGuid():N}@example.com" }).Entity;
            db.LocationMembers.AddRange(
                new LocationMember { LocationId = first, UserId = u.Id, Role = LocationRole.Owner },
                new LocationMember { LocationId = second, UserId = u.Id, Role = LocationRole.Member });
            await db.SaveChangesAsync(Ct);
            return u.Id;
        });
        await PollAsync(node);

        fake.Set(Lviv, 'A');
        await PollAsync(node);
        await PollAsync(node);

        var titles = await node.DbAsync(db => db.Notifications.Where(n => n.UserId == user).Select(n => n.Title).ToListAsync(Ct));
        Assert.Equal(["Повітряна тривога: Батьки, Дача"], titles);
    }

    [Fact]
    public async Task Alert_clear_alert_within_30_seconds_notifies_once()
    {
        await using var node = await StartAsync();
        var location = await LocationAsync(node);
        await PollAsync(node);

        fake.Set(Lviv, 'A');
        await PollAsync(node);
        fake.Set(Lviv, 'N');
        time.Advance(TimeSpan.FromSeconds(10));
        await PollAsync(node);
        Assert.Equal(AlertState.Clear, await node.DbAsync(db => db.Locations.Where(l => l.Id == location).Select(l => l.CurrentAlertState).SingleAsync(Ct)));
        fake.Set(Lviv, 'A');
        time.Advance(TimeSpan.FromSeconds(20));
        await PollAsync(node);

        Assert.Equal([AlertState.AirAlert], await node.DbAsync(db => db.AirAlertEvents.Select(e => e.Kind).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Restart_without_state_change_sends_nothing()
    {
        await using (var first = await StartAsync())
        {
            await LocationAsync(first);
            fake.Set(Lviv, 'A');
            await PollAsync(first);
        }

        await using var second = await StartAsync();
        await PollAsync(second);
        await PollAsync(second);

        Assert.Empty(await second.DbAsync(db => db.AirAlertEvents.ToListAsync(Ct)));
    }

    [Fact]
    public async Task Requests_stay_under_the_per_minute_cap()
    {
        await using var node = await StartAsync();
        await LocationAsync(node);
        for (var i = 0; i < 15; i++)
        {
            await PollAsync(node);
        }

        Assert.Equal(10, fake.Calls);
    }

    [Fact]
    public async Task Failures_in_a_row_make_the_integration_degraded_and_data_stale()
    {
        await using var node = await StartAsync();
        await LocationAsync(node);
        await PollAsync(node);
        fake.Fail = true;
        time.Advance(TimeSpan.FromSeconds(90));
        for (var i = 0; i < 3; i++)
        {
            Assert.NotNull((await PollAsync(node)).Error);
        }

        Assert.Equal(IntegrationStatus.Degraded, await node.DbAsync(db => db.Integrations.Where(i => i.Key == ModeSync.Domain.Integrations.Integration.AirAlerts).Select(i => i.Status).SingleAsync(Ct)));
        await using var scope = node.Services.CreateAsyncScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<AirAlertSync>().FreshnessAsync(Ct)).Stale);
    }

    [Fact]
    public async Task Job_polls_and_reports_metrics()
    {
        await using var node = await StartAsync();
        await LocationAsync(node);
        await node.TriggerAsync(nameof(AirAlertSyncJob));
        var run = (await node.WaitForRunsAsync(nameof(AirAlertSyncJob))).First();

        Assert.Equal(1, System.Text.Json.JsonElement.Parse(run.Metrics!).GetProperty("alerts_in_ua_requests").GetInt64());
    }

    public void Dispose() => fake.Dispose();

    private Task<JobNode> StartAsync() => JobNode.StartAsync(
        containers,
        database,
        settings: new()
        {
            ["Integrations:AlertsInUa:Token"] = "alerts-token",
            ["Integrations:AlertsInUa:BaseUrl"] = "https://alerts.test/",
            ["Integrations:AlertsInUa:PollsPerRun"] = "1",
        },
        services: s =>
        {
            s.AddHttpClient<AirAlertSync>().ConfigurePrimaryHttpMessageHandler(() => fake);
            s.AddSingleton<TimeProvider>(time);
        });

    private static async Task<AirAlertPoll> PollAsync(JobNode node)
    {
        await using var scope = node.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AirAlertSync>().PollAsync(Ct);
    }

    private static Task<Guid> LocationAsync(JobNode node, string name = "Батьки") => node.DbAsync(async db =>
    {
        var location = db.Locations.Add(new Location { Name = name, RegionId = Lviv.ToString(System.Globalization.CultureInfo.InvariantCulture) }).Entity;
        await db.SaveChangesAsync(Ct);
        return location.Id;
    });

    private sealed class MovableTime : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public void Advance(TimeSpan by) => now += by;

        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeAlerts : HttpMessageHandler
    {
        private readonly char[] statuses = new string('N', 40).ToCharArray();

        public int Calls { get; private set; }

        public bool Fail { get; set; }

        public string? Authorization { get; private set; }

        public void Set(int uid, char state) => statuses[uid] = state;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(Fail
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"\"{new string(statuses)}\"", Encoding.UTF8, "application/json") });
        }
    }
}
