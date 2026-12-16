using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModeSync.Domain.Jobs;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Api;
using Quartz;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;
using Serilog;

namespace ModeSync.Tests.Integration.Jobs;

/// <summary>Вузол планувальника для тестів: Quartz у кластері на тестовій БД, як в API.</summary>
public sealed class JobNode : IAsyncDisposable
{
    private readonly IHost host;

    private JobNode(IHost host, LogCapture logs)
    {
        this.host = host;
        Logs = logs;
    }

    public LogCapture Logs { get; }

    public IServiceProvider Services => host.Services;

    public static async Task<JobNode> StartAsync(
        Containers containers,
        string database,
        Action<IQuartzBuilder>? configure = null,
        Dictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:Postgres"] = containers.ConnectionString(database);
        builder.Configuration["ConnectionStrings:Redis"] = containers.RedisConnectionString;
        builder.Configuration.AddInMemoryCollection(settings ?? []);
        builder.Services.AddInfrastructure(builder.Configuration);
        builder.Services.AddJobs(builder.Configuration, configure);
        services?.Invoke(builder.Services);
        var logs = new LogCapture();
        builder.Services.AddSerilog((_, logger) => logger.Enrich.FromLogContext().WriteTo.Sink(logs), preserveStaticLogger: true);
        var node = new JobNode(builder.Build(), logs);

        await using (var scope = node.host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            await db.MigrateWithLockAsync();
            await JobRunPartitions.EnsureAsync(db, DateOnly.FromDateTime(DateTime.UtcNow), 2, CancellationToken.None);
        }

        await node.host.StartAsync();
        return node;
    }

    public async Task TriggerAsync(string jobName) =>
        await (await Services.GetRequiredService<ISchedulerFactory>().GetScheduler()).TriggerJob(new JobKey(jobName));

    public async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> query)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    /// <summary>Чекає, доки <paramref name="count"/> запусків задачі завершаться (не RUNNING).</summary>
    public async Task<List<JobRun>> WaitForRunsAsync(string jobKey, int count = 1, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(30));
        while (true)
        {
            var runs = await DbAsync(db => db.JobRuns.AsNoTracking()
                .Where(r => r.JobKey == jobKey && r.Status != JobRunStatus.Running)
                .OrderBy(r => r.StartedAt).ToListAsync());
            if (runs.Count >= count)
            {
                return runs;
            }

            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException($"Only {runs.Count} of {count} runs of {jobKey} finished.");
            }

            await Task.Delay(200);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await host.StopAsync();
        host.Dispose();
    }
}

public static class TestJobs
{
    public static void AddDurable<T>(this IQuartzBuilder q)
        where T : TrackedJob =>
        q.AddJob<T>(job => job.WithIdentity(typeof(T).Name).StoreDurably());
}

public sealed class ReportingJob : TrackedJob
{
    protected override Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        run.ItemsTotal = 3;
        run.Info("step one", new { queue = "3.2" });
        run.Warn("source answered 429");
        run.ItemSucceeded(2);
        run.ItemWarned();
        run.Metric("api_requests", 2);
        run.Summary = "Updated 2 queues";
        return Task.CompletedTask;
    }
}

public sealed class FailingJob : TrackedJob
{
    protected override Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        run.Info("about to fail");
        throw new InvalidOperationException("source is down");
    }
}

public sealed class TimeoutJob : TrackedJob
{
    public override TimeSpan Timeout => TimeSpan.FromMilliseconds(300);

    protected override Task RunAsync(JobRunContext run, CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
}

public sealed class SlowJob : TrackedJob
{
    protected override Task RunAsync(JobRunContext run, CancellationToken cancellationToken) =>
        Task.Delay(400, cancellationToken);
}
