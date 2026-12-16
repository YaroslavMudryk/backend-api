using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using ModeSync.Infrastructure.Persistence;
using Quartz;
using StackExchange.Redis;

namespace ModeSync.Api.Health;

/// <summary><c>/health</c> — процес живий; <c>/health/ready</c> — PostgreSQL, Redis і Quartz працюють (інакше 503).</summary>
public static class HealthSetup
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static IServiceCollection AddApiHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .Add(Probe<ModeSyncDbContext>("postgres", (db, ct) => db.Database.CanConnectAsync(ct)))
            // PING чекає на підключення, тож одразу після старту не дає хибного «недоступний»; межа — таймаут перевірки.
            .Add(Probe<IConnectionMultiplexer>("redis", async (redis, ct) =>
                await redis.GetDatabase().PingAsync().WaitAsync(ct) >= TimeSpan.Zero))
            .Add(Probe<ISchedulerFactory>("quartz", async (factory, ct) =>
            {
                var scheduler = await factory.GetScheduler(ct);
                var status = await scheduler.GetStatus(ct);
                return status == SchedulerStatus.Running ? true : throw new InvalidOperationException($"Scheduler is {status}");
            }));
        return services;
    }

    public static void MapApiHealthChecks(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { ResponseWriter = WriteJson });
    }

    private static HealthCheckRegistration Probe<T>(string name, Func<T, CancellationToken, Task<bool>> probe)
        where T : notnull =>
        new(name, services => new ProbeCheck<T>(services.GetRequiredService<IServiceScopeFactory>(), probe), HealthStatus.Unhealthy, null, Timeout);

    // {"status":"Unhealthy","checks":{"postgres":"Healthy","redis":"Unhealthy","quartz":"Healthy"}}
    private static Task WriteJson(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => e.Value.Status.ToString()),
        }));
    }

    // Залежність береться з окремого scope: DbContext scoped, а перевірка створюється поза запитом.
    private sealed class ProbeCheck<T>(IServiceScopeFactory scopes, Func<T, CancellationToken, Task<bool>> probe) : IHealthCheck
        where T : notnull
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                return await probe(scope.ServiceProvider.GetRequiredService<T>(), cancellationToken)
                    ? HealthCheckResult.Healthy()
                    : HealthCheckResult.Unhealthy();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return HealthCheckResult.Unhealthy(e.Message, e);
            }
        }
    }
}
