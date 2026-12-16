using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Power;
using ModeSync.Infrastructure.Alerts;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;
using ModeSync.Tests.Integration.Api;
using ModeSync.Tests.Integration.Power;

namespace ModeSync.Tests.Integration.Home;

/// <summary>
/// Сценарій етапу 3: локація з чергою alerts.energy і регіоном тривог; зміна графіка й тривога з'являються в <c>GET /home</c>.
/// </summary>
public sealed class StageThreeScenarioTests : IDisposable
{
    private readonly FakeAlertsEnergy energy = new();
    private readonly Statuses alerts = new();
    private readonly ApiFactory api;

    public StageThreeScenarioTests(Containers containers)
    {
        var kyiv = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        energy.TodayDate = kyiv.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        energy.Today = FakeAlertsEnergy.Hours();
        api = new(containers, "stage3_" + Guid.NewGuid().ToString("N")[..10])
        {
            Settings = new(FakeAlertsEnergy.Settings)
            {
                ["Integrations:AlertsInUa:Token"] = "alerts-token",
                ["Integrations:AlertsInUa:BaseUrl"] = "https://alerts.test/",
            },
            TestServices = s =>
            {
                energy.Register(s);
                s.AddHttpClient<AirAlertSync>().ConfigurePrimaryHttpMessageHandler(() => alerts);
            },
        };
        CurrentHour = kyiv.Hour;
    }

    private int CurrentHour { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Schedule_change_and_air_alert_reach_the_home_screen()
    {
        var subject = Guid.NewGuid().ToString("N");
        var me = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com"));
        var created = await me.PostAsJsonAsync("/locations", new { name = "Квартира", template = "EMPTY", region_id = "27" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var flat = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await me.PutAsJsonAsync($"/locations/{flat}/power", new { katottg = FakeAlertsEnergy.Lviv, group = "1.1" }, Ct)).StatusCode);
        await AlertsPollAsync();
        Assert.Equal("ON", await PowerOnHomeAsync(me));

        // Обленерго вносить відключення на поточну годину: синхронізація й такт стану оновлюють головний екран.
        energy.Today = FakeAlertsEnergy.Hours((CurrentHour, 1));
        energy.LastUpdated = "2026-12-16T12:00:00.000Z";
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var sync = scope.ServiceProvider.GetRequiredService<PowerScheduleSync>();
            var source = await scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().PowerSources.SingleAsync(s => s.Katottg == FakeAlertsEnergy.Lviv, Ct);
            await sync.SyncAsync(source, PowerRequestKind.Sync, Ct);
            await sync.TickAsync(Ct);
        }

        Assert.Equal("OFF", await PowerOnHomeAsync(me));

        // Тривога у Львівській області — у банері безпеки після одного опитування.
        alerts.Value[27] = 'A';
        await AlertsPollAsync();
        var home = await me.GetFromJsonAsync<JsonElement>("/home", Ct);
        Assert.Equal("AIR_ALERT", home.GetProperty("safety")[0].GetProperty("kind").GetString());
        Assert.Equal("AIR_ALERT", home.GetProperty("active").GetProperty("alert_state").GetString());
    }

    public void Dispose()
    {
        api.Dispose();
        energy.Dispose();
        alerts.Dispose();
    }

    private static async Task<string?> PowerOnHomeAsync(HttpClient me) =>
        (await me.GetFromJsonAsync<JsonElement>("/home", Ct)).GetProperty("active").GetProperty("power_state").GetString();

    private async Task AlertsPollAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        Assert.Null((await scope.ServiceProvider.GetRequiredService<AirAlertSync>().PollAsync(Ct)).Error);
    }

    private sealed class Statuses : HttpMessageHandler
    {
        public char[] Value { get; } = new string('N', 32).ToCharArray();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"\"{new string(Value)}\"", Encoding.UTF8, "application/json") });
    }
}
