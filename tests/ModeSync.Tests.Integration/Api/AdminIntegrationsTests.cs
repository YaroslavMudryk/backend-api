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

    public void Dispose() => api.Dispose();

    private async Task MeterAsync(Func<IntegrationMeter, Task> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<IntegrationMeter>());
    }
}
