using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Jobs;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>Тестова задача: показує, що планувальник живий. Раз на 5 хв.</summary>
public sealed class HeartbeatJob : TrackedJob
{
    public override TimeSpan Timeout => TimeSpan.FromSeconds(30);

    protected override Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        run.Info("Heartbeat");
        run.Summary = $"Alive on {Environment.MachineName}";
        return Task.CompletedTask;
    }
}

/// <summary>Раз на хвилину позначає ABANDONED запуски, що лишились RUNNING після свого дедлайну (вузол упав).</summary>
public sealed class JobRunWatchdogJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    public override TimeSpan Timeout => TimeSpan.FromSeconds(30);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var abandoned = await db.JobRuns
            .Where(r => r.Status == JobRunStatus.Running && r.DeadlineAt < now)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Status, JobRunStatus.Abandoned)
                    .SetProperty(r => r.FinishedAt, now)
                    .SetProperty(r => r.ErrorMessage, "The run exceeded its timeout and its node stopped reporting."),
                cancellationToken);

        run.ItemSucceeded(abandoned);
        run.Summary = abandoned == 0 ? "No stuck runs" : $"Marked {abandoned} runs as abandoned";
        if (abandoned > 0)
        {
            run.Info(run.Summary);
        }
    }
}

/// <summary>
/// Щодня: створює партиції наперед, рахує <see cref="JobDailyStat"/>, видаляє успішні запуски старші за 14 днів,
/// усі старші за 90 днів (разом із партиціями) і статистику старшу за рік.
/// </summary>
public sealed class JobRetentionJob(ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    public static readonly TimeSpan SuccessfulRetention = TimeSpan.FromDays(14);
    public static readonly TimeSpan ProblemRetention = TimeSpan.FromDays(90);
    public const int StatsRetentionDays = 365;

    /// <summary>Статуси з коротким зберіганням; решта (попередження, помилки, завислі) — 90 днів.</summary>
    private static readonly JobRunStatus[] ShortLived = [JobRunStatus.Succeeded, JobRunStatus.Skipped, JobRunStatus.Cancelled];

    public override TimeSpan Timeout => TimeSpan.FromMinutes(10);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        await JobRunPartitions.EnsureAsync(db, today, 4, cancellationToken);
        run.Metric("stat_rows", await AggregateAsync(today.AddDays(-3), today, cancellationToken));

        var shortCutoff = now - SuccessfulRetention;
        run.Metric("log_entries_deleted", await db.JobRunLogEntries
            .Where(e => db.JobRuns.Any(r => r.Id == e.JobRunId && ShortLived.Contains(r.Status) && r.StartedAt < shortCutoff))
            .ExecuteDeleteAsync(cancellationToken));
        run.Metric("runs_deleted", await db.JobRuns
            .Where(r => ShortLived.Contains(r.Status) && r.StartedAt < shortCutoff)
            .ExecuteDeleteAsync(cancellationToken));

        // Старі партиції видаляються цілком; DELETE прибирає те, що лежить у DEFAULT.
        var longCutoff = now - ProblemRetention;
        run.Metric("log_entries_deleted", await db.JobRunLogEntries.Where(e => e.At < longCutoff).ExecuteDeleteAsync(cancellationToken));
        run.Metric("runs_deleted", await db.JobRuns.Where(r => r.StartedAt < longCutoff).ExecuteDeleteAsync(cancellationToken));
        run.Metric("partitions_dropped", await JobRunPartitions.DropOlderThanAsync(db, DateOnly.FromDateTime(longCutoff.UtcDateTime), cancellationToken));

        var statsCutoff = today.AddDays(-StatsRetentionDays);
        run.Metric("stats_deleted", await db.JobDailyStats.Where(s => s.Date < statsCutoff).ExecuteDeleteAsync(cancellationToken));

        run.Summary = $"Deleted {run.Metrics["runs_deleted"]} runs, dropped {run.Metrics["partitions_dropped"]} partitions";
    }

    /// <summary>Перераховує статистику за дні [from, to) — ідемпотентно.</summary>
    private Task<int> AggregateAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return db.Database.ExecuteSqlAsync($"""
            INSERT INTO job_daily_stats (job_key, date, succeeded, succeeded_with_warnings, failed, cancelled, skipped, abandoned, p50_ms, p95_ms, max_ms)
            SELECT job_key, (started_at AT TIME ZONE 'UTC')::date,
                count(*) FILTER (WHERE status = 'Succeeded'),
                count(*) FILTER (WHERE status = 'SucceededWithWarnings'),
                count(*) FILTER (WHERE status = 'Failed'),
                count(*) FILTER (WHERE status = 'Cancelled'),
                count(*) FILTER (WHERE status = 'Skipped'),
                count(*) FILTER (WHERE status = 'Abandoned'),
                coalesce(percentile_cont(0.5) WITHIN GROUP (ORDER BY duration_ms), 0)::int,
                coalesce(percentile_cont(0.95) WITHIN GROUP (ORDER BY duration_ms), 0)::int,
                coalesce(max(duration_ms), 0)
            FROM job_runs
            WHERE started_at >= {start} AND started_at < {end} AND status <> 'Running'
            GROUP BY 1, 2
            ON CONFLICT (job_key, date) DO UPDATE SET
                succeeded = excluded.succeeded, succeeded_with_warnings = excluded.succeeded_with_warnings,
                failed = excluded.failed, cancelled = excluded.cancelled, skipped = excluded.skipped,
                abandoned = excluded.abandoned, p50_ms = excluded.p50_ms, p95_ms = excluded.p95_ms, max_ms = excluded.max_ms
            """, cancellationToken);
    }
}
