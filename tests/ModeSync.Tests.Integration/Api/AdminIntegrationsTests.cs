using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Integrations;
using ModeSync.Infrastructure.Integrations;

namespace ModeSync.Tests.Integration.Api;

public sealed class AdminIntegrationsTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "admin_int_" + Guid.NewGuid().ToString("N")[..12])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Counters_grow_after_requests_and_admins_get_one_incident()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        var now = DateTimeOffset.UtcNow;
        var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        await MeterAsync(async meter =>
        {
            await meter.StateAsync("test-source", "Test", Ct);
            for (var i = 0; i < 11; i++)
            {
                Assert.True(await meter.TryCountAsync("test-source", UsageGranularity.Minute, minute, 100, Ct));
                await meter.FailedAsync("test-source", UsageGranularity.Minute, minute, now, "502 Bad Gateway", rateLimited: i == 0, null, Ct);
            }
        });

        var list = await admin.GetFromJsonAsync<JsonElement>("/admin/integrations", Ct);
        var source = list.EnumerateArray().Single(i => i.GetProperty("key").GetString() == "test-source");
        Assert.Equal("FAILING", source.GetProperty("status").GetString());
        var usage = source.GetProperty("usage")[0];
        Assert.Equal((11, 11, 1), (usage.GetProperty("requests").GetInt32(), usage.GetProperty("errors").GetInt32(), usage.GetProperty("rate_limited").GetInt32()));

        // DEGRADED на третій помилці дав повідомлення; FAILING через кілька секунд — ні (одна проблема — раз на 30 хв).
        var incidents = await admin.GetFromJsonAsync<JsonElement>("/admin/integrations/incidents", Ct);
        Assert.Equal(["DEGRADED"], incidents.EnumerateArray().Select(i => i.GetProperty("status").GetString()));
    }

    [Fact]
    public async Task Disabled_integration_makes_no_requests()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        await MeterAsync(meter => meter.StateAsync("test-off", "Test", Ct));

        var off = await admin.PatchAsJsonAsync("/admin/integrations/test-off", new { enabled = false }, Ct);

        Assert.Equal("DISABLED", (await off.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString());
        await MeterAsync(async meter => Assert.False(await meter.TryCountAsync("test-off", UsageGranularity.Day, DateTimeOffset.UtcNow.Date, 100, Ct)));
        var user = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com"));
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/admin/integrations", Ct)).StatusCode);
    }

    [Fact]
    public async Task Usage_over_80_percent_notifies_admins_once_per_30_minutes()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        var now = DateTimeOffset.UtcNow;
        var day = AdminAlerts.Bucket(UsageGranularity.Day, now);
        await MeterAsync(async meter =>
        {
            await meter.StateAsync("test-quota", "Test", Ct);
            for (var i = 0; i < 9; i++)
            {
                Assert.True(await meter.TryCountAsync("test-quota", UsageGranularity.Day, day, 10, Ct));
            }
        });

        await AlertsAsync(now);
        await AlertsAsync(now.AddMinutes(10));

        var limits = await admin.GetFromJsonAsync<JsonElement>("/admin/integrations/limits", Ct);
        Assert.Equal(90, limits.EnumerateArray().Single(l => l.GetProperty("key").GetString() == "test-quota").GetProperty("percent").GetInt32());
        var alerts = (await admin.GetFromJsonAsync<JsonElement>("/notifications", Ct)).EnumerateArray().Select(n => n.GetProperty("title").GetString()).ToList();
        Assert.Equal(["test-quota: 90 %"], alerts);

        await AlertsAsync(now.AddMinutes(31));
        Assert.Equal(2, (await admin.GetFromJsonAsync<JsonElement>("/notifications", Ct)).GetArrayLength());
    }

    [Fact]
    public async Task Admin_interval_limits_how_often_requests_go_and_changes_are_audited()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        await MeterAsync(meter => meter.StateAsync("test-slow", "Test", Ct));

        var set = await admin.PatchAsJsonAsync("/admin/integrations/test-slow", new { min_interval_seconds = 600 }, Ct);

        Assert.Equal(600, (await set.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("admin_interval_seconds").GetInt32());
        var day = AdminAlerts.Bucket(UsageGranularity.Day, DateTimeOffset.UtcNow);
        await MeterAsync(async meter =>
        {
            Assert.True(await meter.TryCountAsync("test-slow", UsageGranularity.Day, day, 100, Ct));
            Assert.False(await meter.TryCountAsync("test-slow", UsageGranularity.Day, day, 100, Ct));
        });
    }

    [Fact]
    public async Task Health_lists_every_component_and_test_reports_the_result()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));

        var health = await admin.GetFromJsonAsync<JsonElement>("/admin/health", Ct);
        var components = health.GetProperty("components").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("status").GetString());
        Assert.Equal(["api", "postgres", "redis", "quartz", "sse", "fcm", "email"], components.Keys);
        Assert.Equal(("OK", "OK", "NOT_CONFIGURED"), (components["postgres"], components["redis"], components["fcm"]));

        // Без токена alerts.in.ua перевірка не робить запиту й показує причину.
        var test = await (await admin.PostAsync("/admin/integrations/air-alerts/test", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.False(test.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrEmpty(test.GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/admin/integrations/unknown/test", null, Ct)).StatusCode);
    }

    private async Task AlertsAsync(DateTimeOffset now)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSync.Infrastructure.Persistence.ModeSyncDbContext>();
        await AdminAlerts.RunAsync(db, scope.ServiceProvider.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>(), now, Ct);
    }

    public void Dispose() => api.Dispose();

    private async Task MeterAsync(Func<IntegrationMeter, Task> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<IntegrationMeter>());
    }
}
