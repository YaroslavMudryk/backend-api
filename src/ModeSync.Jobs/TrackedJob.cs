using Quartz;
using Serilog.Context;

namespace ModeSync.Jobs;

/// <summary>
/// Базовий клас усіх фонових задач. <see cref="JobRunListener"/> створює запис <c>JobRun</c> і закриває його,
/// а задача звітує через <see cref="JobRunContext"/>. Одна задача не виконується паралельно навіть у кластері.
/// </summary>
[DisallowConcurrentExecution]
public abstract class TrackedJob : IJob
{
    /// <summary>Запуск, який для цього екземпляра задачі відкрив <see cref="JobRunListener"/>.</summary>
    internal JobRunContext? Run { get; set; }

    /// <summary>Скільки задача може виконуватись; після цього вона скасовується і стає FAILED.</summary>
    public virtual TimeSpan Timeout => TimeSpan.FromMinutes(5);

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        var run = Run ?? throw new InvalidOperationException($"{nameof(JobRunListener)} is not registered.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        using (LogContext.PushProperty("job_run_id", run.RunId))
        using (LogContext.PushProperty("job_key", context.JobDetail.Key.Name))
        using (LogContext.PushProperty("correlation_id", run.CorrelationId))
        {
            try
            {
                await RunAsync(run, timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                run.TimedOut = true;
                throw new TimeoutException($"Job exceeded its timeout of {Timeout}.");
            }
        }
    }

    protected abstract Task RunAsync(JobRunContext run, CancellationToken cancellationToken);
}
