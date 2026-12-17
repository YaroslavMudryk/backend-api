using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ModeSync.Api.Stream;
using ModeSync.Application;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Alerts;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;
using ModeSync.Infrastructure.Rates;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Api.Admin;

/// <param name="Status"><c>OK</c>, <c>DOWN</c> або <c>NOT_CONFIGURED</c>.</param>
public sealed record HealthComponent(string Name, string Status, double? LatencyMs = null, string? Detail = null);

public sealed record AdminHealthResponse(string Status, DateTimeOffset CheckedAt, IReadOnlyList<HealthComponent> Components);

public sealed record IntegrationUsagePercent(string Key, int Used, int Limit, int Percent);

public sealed record IntegrationTestResponse(bool Ok, double LatencyMs, string? Error, AdminIntegrationResponse Integration);

/// <summary>Стан системи: компоненти, використання лімітів, історія запитів і перевірка інтеграції одним запитом.</summary>
public static class AdminSystem
{
    public static void MapAdminSystem(this RouteGroupBuilder admin)
    {
        admin.MapGet("/health", Health).WithTags("Admin: system");
        var integrations = admin.MapGroup("/integrations").WithTags("Admin: integrations");
        integrations.MapGet("/limits", Limits);
        integrations.MapGet("/{key}/usage", Usage);
        integrations.MapPost("/{key}/test", Test);
    }

    /// <summary>API, PostgreSQL, Redis, Quartz (перевірки <c>/health/ready</c>), SSE на цьому вузлі, FCM і email.</summary>
    private static async Task<AdminHealthResponse> Health(
        HealthCheckService checks, StreamHub hub, IOptions<FcmOptions> fcm, IEmailSender email, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var report = await checks.CheckHealthAsync(ct);
        var now = time.GetUtcNow();
        var hour = now.AddHours(-1);
        var failed = await db.NotificationDeliveries.Where(d => d.Status == DeliveryStatus.Failed)
            .Join(db.Notifications.Where(n => n.CreatedAt >= hour), d => d.NotificationId, n => n.Id, (d, _) => d.Channel).ToListAsync(ct);
        List<HealthComponent> components =
        [
            new("api", "OK"),
            .. report.Entries.Select(e => new HealthComponent(
                e.Key, e.Value.Status == HealthStatus.Healthy ? "OK" : "DOWN", e.Value.Duration.TotalMilliseconds, e.Value.Description)),
            new("sse", "OK", Detail: $"{hub.Count} connections on this node"),
            Channel("fcm", !string.IsNullOrWhiteSpace(fcm.Value.ServiceAccountJson), failed.Count(c => c == NotificationChannels.Push)),
            Channel("email", email.Configured, failed.Count(c => c == NotificationChannels.Email)),
        ];
        return new(components.Any(c => c.Status == "DOWN") ? "DOWN" : "OK", now, components);
    }

    private static HealthComponent Channel(string name, bool configured, int failedLastHour) =>
        new(name, configured ? "OK" : "NOT_CONFIGURED", Detail: $"{failedLastHour} failed deliveries in the last hour");

    /// <summary>Використання поточного вікна ліміту кожної інтеграції.</summary>
    private static async Task<List<IntegrationUsagePercent>> Limits(ModeSyncDbContext db, TimeProvider time, CancellationToken ct) =>
        [.. (await AdminAlerts.UsageAsync(db, time.GetUtcNow(), ct)).Select(u => new IntegrationUsagePercent(u.Key, u.Used, u.Limit, u.Used * 100 / u.Limit))];

    /// <summary>Історія запитів за вікнами: хвилини за останню годину, години за 2 доби, доби за 30 днів.</summary>
    private static async Task<List<UsageWindow>> Usage(string key, UsageGranularity? granularity, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var g = granularity ?? UsageGranularity.Hour;
        var now = time.GetUtcNow();
        var since = g switch { UsageGranularity.Minute => now.AddHours(-1), UsageGranularity.Hour => now.AddDays(-2), _ => now.AddDays(-30) };
        return await db.IntegrationUsages.AsNoTracking().Where(u => u.IntegrationKey == key && u.Granularity == g && u.BucketStart >= since).OrderBy(u => u.BucketStart)
            .Select(u => new UsageWindow(u.Granularity, u.BucketStart, u.Requests, u.Errors, u.RateLimited)).ToListAsync(ct);
    }

    /// <summary>«Перевірити зараз»: один запит до джерела тим самим кодом, що й фонові задачі, і стан після нього.</summary>
    private static async Task<IntegrationTestResponse> Test(string key, IServiceProvider services, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        string? error = key switch
        {
            Integration.AlertsEnergy => (await services.GetRequiredService<AlertsEnergyClient>().LastUpdatedAsync(ct)).Error,
            Integration.AirAlerts => (await services.GetRequiredService<AirAlertSync>().PollAsync(ct)).Error,
            Integration.Nbu or Integration.Privat or Integration.Mono =>
                (await services.GetRequiredService<FxRatesSync>().SyncAsync(ct)).SingleOrDefault(r => r.Integration == key)?.Error ?? "skipped",
            Integration.OpenMeteo => await services.GetRequiredService<WeatherService>().GetAsync(50.45, 30.52, ct) is null ? "no_data" : null,
            _ => throw new AppException(ErrorKind.NotFound, "integration_test_unsupported"),
        };
        watch.Stop();
        var state = (await AdminIntegrations.ListAsync(db, time, ct)).Single(i => i.Key == key);
        return new(error is null, watch.Elapsed.TotalMilliseconds, error, state);
    }
}
