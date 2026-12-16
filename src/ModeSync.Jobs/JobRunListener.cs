using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModeSync.Domain.Jobs;
using ModeSync.Infrastructure.Persistence;
using Quartz;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Jobs;

/// <summary>
/// Глобальний слухач Quartz: створює <see cref="JobRun"/> перед стартом кожної задачі, закриває після,
/// і записує пропущені через misfire запуски як SKIPPED.
/// </summary>
public sealed partial class JobRunListener(IServiceScopeFactory scopes, TimeProvider time, ILoggerFactory loggers)
    : IJobListener, ITriggerListener
{
    /// <summary>Ключі даних тригера, з якими адмінка запускає задачу вручну чи повторно (етап 7).</summary>
    public const string TriggeredByKey = "triggered_by";
    public const string RetryOfRunIdKey = "retry_of_run_id";
    public const string AttemptKey = "attempt";

    private static readonly TimeSpan MisfireThreshold = TimeSpan.FromMinutes(1);

    private readonly ILogger logger = loggers.CreateLogger<JobRunListener>();

    public string Name => nameof(JobRunListener);

    public async ValueTask JobToBeExecuted(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (context.JobInstance is not TrackedJob job)
        {
            return;
        }

        var data = context.MergedJobDataMap;
        var now = time.GetUtcNow();
        var run = new JobRun
        {
            JobKey = context.JobDetail.Key.Name,
            Trigger = TriggerOf(context),
            TriggeredBy = Guid.TryParse(data.GetString(TriggeredByKey), out var by) ? by : null,
            Node = context.Scheduler.SchedulerInstanceId,
            Attempt = int.TryParse(data.GetString(AttemptKey), out var attempt) ? attempt : 1,
            RetryOfRunId = Guid.TryParse(data.GetString(RetryOfRunIdKey), out var retryOf) ? retryOf : null,
            Status = JobRunStatus.Running,
            StartedAt = now,
            DeadlineAt = now + job.Timeout,
            CorrelationId = Guid.CreateVersion7().ToString("N"),
        };

        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            db.JobRuns.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        var runLogger = loggers.CreateLogger($"ModeSync.Jobs.{run.JobKey}");
        job.Run = new JobRunContext(run.Id, run.StartedAt, run.CorrelationId, runLogger, time);
    }

    public async ValueTask JobWasExecuted(IJobExecutionContext context, JobExecutionException? jobException, CancellationToken cancellationToken = default)
    {
        if (context.JobInstance is not TrackedJob { Run: { } ctx })
        {
            return;
        }

        try
        {
            // Quartz загортає виняток задачі (JobExecutionException → JobExecutionProcessException → наш).
            Exception? error = jobException;
            while (error is SchedulerException { InnerException: { } inner })
            {
                error = inner;
            }

            var cancelled = error is OperationCanceledException && !ctx.TimedOut;
            if (cancelled)
            {
                error = null;
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            var run = await db.JobRuns.FindAsync([ctx.RunId, ctx.StartedAt], CancellationToken.None);
            if (run is null)
            {
                return;
            }

            var now = time.GetUtcNow();
            run.Status = ctx.DecideStatus(error, cancelled);
            run.FinishedAt = now;
            run.DurationMs = (int)(now - run.StartedAt).TotalMilliseconds;
            run.ItemsTotal = ctx.ItemsTotal;
            run.ItemsSucceeded = ctx.ItemsSucceeded;
            run.ItemsWarned = ctx.ItemsWarned;
            run.ItemsFailed = ctx.ItemsFailed;
            run.ItemsSkipped = ctx.ItemsSkipped;
            run.Summary = ctx.Summary;
            run.Metrics = ctx.Metrics.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(ctx.Metrics);
            run.WarningsCount = ctx.WarningsCount;
            run.ErrorsCount = ctx.ErrorsCount;
            run.ErrorType = error?.GetType().FullName;
            run.ErrorMessage = error?.Message;
            run.StackTrace = error?.ToString();
            db.JobRunLogEntries.AddRange(ctx.LogEntries());

            // Завершення пишемо навіть під час зупинки вузла, тому без токена скасування.
            await db.SaveChangesAsync(CancellationToken.None);
        }
#pragma warning disable CA1031 // слухач не має ламати планувальник
        catch (Exception e)
#pragma warning restore CA1031
        {
            LogCloseFailed(logger, e, ctx.RunId);
        }
    }

    public async ValueTask TriggerMisfired(ITrigger trigger, IScheduler scheduler, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        db.JobRuns.Add(new JobRun
        {
            JobKey = trigger.JobKey.Name,
            Trigger = JobRunTrigger.Misfire,
            Node = scheduler.SchedulerInstanceId,
            Status = JobRunStatus.Skipped,
            StartedAt = now,
            FinishedAt = now,
            DurationMs = 0,
            DeadlineAt = now,
            Summary = "Missed run: the job was paused, already running or no node was up.",
            CorrelationId = Guid.CreateVersion7().ToString("N"),
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private static JobRunTrigger TriggerOf(IJobExecutionContext context)
    {
        var data = context.MergedJobDataMap;
        if (data.ContainsKey(RetryOfRunIdKey))
        {
            return JobRunTrigger.Retry;
        }

        if (data.ContainsKey(TriggeredByKey) || data.ContainsKey("QRTZ_MANUAL_TRIGGER"))
        {
            return JobRunTrigger.Manual;
        }

        return context.ScheduledFireTimeUtc is { } scheduled && context.FireTimeUtc - scheduled > MisfireThreshold
            ? JobRunTrigger.Misfire
            : JobRunTrigger.Schedule;
    }

    [LoggerMessage(LogLevel.Error, "Could not close job run {JobRunId}")]
    private static partial void LogCloseFailed(ILogger logger, Exception exception, Guid jobRunId);
}
