using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

/// <summary>Спільні сервіси етапу 0.7: health checks, аудит, мова відповідей.</summary>
public sealed class SharedServicesTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "shared");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ready_is_healthy_when_all_dependencies_work()
    {
        // Планувальник стартує у фоні після запуску хоста; доти сервіс чесно «не готовий», як і в оркестраторі.
        var client = api.CreateClient();
        var response = await client.GetAsync("/health/ready", Ct);
        for (var i = 0; i < 50 && response.StatusCode != HttpStatusCode.OK; i++)
        {
            await Task.Delay(200, Ct);
            response = await client.GetAsync("/health/ready", Ct);
        }

        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var check in new[] { "postgres", "redis", "quartz" })
        {
            Assert.Equal("Healthy", body.GetProperty("checks").GetProperty(check).GetString());
        }
    }

    [Fact]
    public async Task Ready_is_503_when_redis_is_down_but_live_stays_200()
    {
        using var noRedis = new ApiFactory(containers, "shared_noredis")
        {
            Settings = { ["ConnectionStrings:Redis"] = "127.0.0.1:1,connectTimeout=500" },
        };
        var client = noRedis.CreateClient();

        var ready = await client.GetAsync("/health/ready", Ct);
        var body = await ready.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unhealthy", body.GetProperty("checks").GetProperty("redis").GetString());
        Assert.Equal("Healthy", body.GetProperty("checks").GetProperty("postgres").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Ct)).StatusCode);
    }

    [Fact]
    public async Task Audit_record_keeps_author_action_target_old_and_new_values_and_reason()
    {
        Guid adminId, targetUserId;
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().Users;
            var admin = users.Add(new User { Email = $"admin-{Guid.NewGuid():N}@example.com" }).Entity;
            var target = users.Add(new User { Email = $"user-{Guid.NewGuid():N}@example.com" }).Entity;
            (adminId, targetUserId) = (admin.Id, target.Id);
            scope.ServiceProvider.GetRequiredService<CurrentUser>().UserId = adminId;
            scope.ServiceProvider.GetRequiredService<IAuditLog>().Record(
                "notification_settings.update",
                before: new { QuietHoursStart = "22:00" },
                after: new { QuietHoursStart = "23:00" },
                reason: "user request",
                targetUserId: targetUserId,
                targetRef: "quiet_hours");
            await scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().SaveChangesAsync(Ct);
        }

        await using var read = api.Services.CreateAsyncScope();
        var entry = await read.ServiceProvider.GetRequiredService<ModeSyncDbContext>().AdminAuditLogs
            .SingleAsync(e => e.AdminId == adminId, Ct);

        Assert.Equal("notification_settings.update", entry.Action);
        Assert.Equal(targetUserId, entry.TargetUserId);
        Assert.Equal("quiet_hours", entry.TargetRef);
        Assert.Equal("user request", entry.Reason);
        Assert.Equal("22:00", JsonElement.Parse(entry.Before!).GetProperty("quiet_hours_start").GetString());
        Assert.Equal("23:00", JsonElement.Parse(entry.After!).GetProperty("quiet_hours_start").GetString());
        Assert.True(entry.CreatedAt > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task Audit_requires_an_author()
    {
        await using var scope = api.Services.CreateAsyncScope();

        Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IAuditLog>().Record("job.trigger", null, null));
    }

    [Theory]
    [InlineData(null, "Не знайдено")]
    [InlineData("en-US,en;q=0.9", "Not found")]
    [InlineData("de", "Не знайдено")]
    public async Task Error_title_is_in_the_request_language(string? acceptLanguage, string title)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/no-such-route");
        if (acceptLanguage is not null)
        {
            request.Headers.Add("Accept-Language", acceptLanguage);
        }

        var response = await api.CreateClient().SendAsync(request, Ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(title, body.GetProperty("title").GetString());
    }

    public void Dispose() => api.Dispose();
}
