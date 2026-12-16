using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Jobs;
using ModeSync.Jobs;
using Serilog.Events;

namespace ModeSync.Tests.Integration.Jobs;

public class JobRunTests(Containers containers)
{
    [Fact]
    public async Task Run_is_recorded_with_log_counters_metrics_and_correlation()
    {
        await using var node = await JobNode.StartAsync(containers, "jobs", q => q.AddDurable<ReportingJob>());

        await node.TriggerAsync(nameof(ReportingJob));
        var run = (await node.WaitForRunsAsync(nameof(ReportingJob))).Last();

        Assert.Equal(JobRunStatus.SucceededWithWarnings, run.Status);
        Assert.Equal(JobRunTrigger.Manual, run.Trigger);
        Assert.False(string.IsNullOrEmpty(run.Node));
        Assert.NotNull(run.FinishedAt);
        Assert.NotNull(run.DurationMs);
        Assert.Equal((3, 2, 1, 1), (run.ItemsTotal, run.ItemsSucceeded, run.ItemsWarned, run.WarningsCount));
        Assert.Equal("Updated 2 queues", run.Summary);
        Assert.Equal(2, JsonElement.Parse(run.Metrics!).GetProperty("api_requests").GetInt32());
        Assert.Matches("^[0-9a-f]{32}$", run.CorrelationId);

        var entries = await node.DbAsync(db => db.JobRunLogEntries.Where(e => e.JobRunId == run.Id).OrderBy(e => e.Id).ToListAsync());
        Assert.Equal([JobLogLevel.Info, JobLogLevel.Warn], entries.Select(e => e.Level));
        Assert.Equal("3.2", JsonElement.Parse(entries[0].Data!).GetProperty("queue").GetString());

        // Кожен рядок журналу є і в загальних логах з тим самим job_run_id і correlation_id.
        var logged = node.Logs.WithProperty("job_run_id", run.Id.ToString()).ToList();
        Assert.Contains(logged, e => e.Properties["JobMessage"].ToString() == "\"step one\"");
        Assert.Contains(logged, e => e.Level == LogEventLevel.Warning && e.Properties["JobMessage"].ToString() == "\"source answered 429\"");
        Assert.All(logged, e => Assert.Equal($"\"{run.CorrelationId}\"", e.Properties["correlation_id"].ToString()));
    }

    [Fact]
    public async Task Exception_and_timeout_make_run_failed_with_error_details()
    {
        await using var node = await JobNode.StartAsync(containers, "jobs", q =>
        {
            q.AddDurable<FailingJob>();
            q.AddDurable<TimeoutJob>();
        });

        await node.TriggerAsync(nameof(FailingJob));
        await node.TriggerAsync(nameof(TimeoutJob));
        var failed = (await node.WaitForRunsAsync(nameof(FailingJob))).Last();
        var timedOut = (await node.WaitForRunsAsync(nameof(TimeoutJob))).Last();

        Assert.Equal(JobRunStatus.Failed, failed.Status);
        Assert.Equal("System.InvalidOperationException", failed.ErrorType);
        Assert.Equal("source is down", failed.ErrorMessage);
        Assert.Contains("FailingJob", failed.StackTrace, StringComparison.Ordinal);

        Assert.Equal(JobRunStatus.Failed, timedOut.Status);
        Assert.Equal("System.TimeoutException", timedOut.ErrorType);
    }

    [Fact]
    public async Task Watchdog_marks_runs_past_their_deadline_as_abandoned()
    {
        await using var node = await JobNode.StartAsync(containers, "jobs");
        var now = DateTimeOffset.UtcNow;
        var stuck = NewRun("CrashedNodeJob", JobRunStatus.Running, now.AddMinutes(-10), deadline: now.AddMinutes(-5));
        var healthy = NewRun("LongJob", JobRunStatus.Running, now.AddMinutes(-1), deadline: now.AddMinutes(10));
        await node.DbAsync(db =>
        {
            db.JobRuns.AddRange(stuck, healthy);
            return db.SaveChangesAsync();
        });

        var before = (await node.WaitForRunsAsync(nameof(JobRunWatchdogJob), 0)).Count;
        await node.TriggerAsync(nameof(JobRunWatchdogJob));
        await node.WaitForRunsAsync(nameof(JobRunWatchdogJob), before + 1);

        var statuses = await node.DbAsync(db => db.JobRuns.Where(r => r.Id == stuck.Id || r.Id == healthy.Id)
            .ToDictionaryAsync(r => r.Id, r => r.Status));
        Assert.Equal(JobRunStatus.Abandoned, statuses[stuck.Id]);
        Assert.Equal(JobRunStatus.Running, statuses[healthy.Id]);
    }

    [Fact]
    public async Task Two_nodes_never_run_the_same_job_at_the_same_time()
    {
        await using var a = await JobNode.StartAsync(containers, "cluster", q => q.AddDurable<SlowJob>());
        await using var b = await JobNode.StartAsync(containers, "cluster", q => q.AddDurable<SlowJob>());

        for (var i = 0; i < 3; i++)
        {
            await a.TriggerAsync(nameof(SlowJob));
            await b.TriggerAsync(nameof(SlowJob));
        }

        var runs = await a.WaitForRunsAsync(nameof(SlowJob), 6, TimeSpan.FromSeconds(90));

        Assert.All(runs, r => Assert.Equal(JobRunStatus.Succeeded, r.Status));
        Assert.All(runs.Zip(runs.Skip(1)), pair => Assert.True(pair.Second.StartedAt >= pair.First.FinishedAt,
            $"{pair.First.Node} and {pair.Second.Node} overlapped"));
    }

    [Fact]
    public async Task Retention_deletes_only_expired_runs_by_status_and_aggregates_stats()
    {
        await using var node = await JobNode.StartAsync(containers, "retention");
        var now = DateTimeOffset.UtcNow;
        var oldDay = DateOnly.FromDateTime(now.AddDays(-100).UtcDateTime);
        await node.DbAsync(async db =>
        {
            await JobRunPartitions.EnsureAsync(db, oldDay, 1, CancellationToken.None);
            return 0;
        });

        var success20 = NewRun("R", JobRunStatus.Succeeded, now.AddDays(-20));
        var success10 = NewRun("R", JobRunStatus.Succeeded, now.AddDays(-10));
        var failed20 = NewRun("R", JobRunStatus.Failed, now.AddDays(-20));
        var warned100 = NewRun("R", JobRunStatus.SucceededWithWarnings, now.AddDays(-100));
        var yesterday = NewRun("R", JobRunStatus.Succeeded, now.AddDays(-1), durationMs: 120);
        var successLog = new JobRunLogEntry { JobRunId = success20.Id, At = success20.StartedAt, Message = "old" };
        var failedLog = new JobRunLogEntry { JobRunId = failed20.Id, At = failed20.StartedAt, Message = "keep" };
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        await node.DbAsync(db =>
        {
            db.JobRuns.AddRange(success20, success10, failed20, warned100, yesterday);
            db.JobRunLogEntries.AddRange(successLog, failedLog);
            db.JobDailyStats.AddRange(
                new JobDailyStat { JobKey = "R", Date = today.AddDays(-400) },
                new JobDailyStat { JobKey = "R", Date = today.AddDays(-300) });
            return db.SaveChangesAsync();
        });

        await node.TriggerAsync(nameof(JobRetentionJob));
        var retention = (await node.WaitForRunsAsync(nameof(JobRetentionJob))).Last();
        Assert.Equal(JobRunStatus.Succeeded, retention.Status);

        var left = await node.DbAsync(db => db.JobRuns.Where(r => r.JobKey == "R").Select(r => r.Id).ToListAsync());
        Assert.Equal(new[] { success10.Id, failed20.Id, yesterday.Id }.Order(), left.Order());
        var logs = await node.DbAsync(db => db.JobRunLogEntries.Select(e => e.Message).ToListAsync());
        Assert.Contains("keep", logs);
        Assert.DoesNotContain("old", logs);
        var stats = await node.DbAsync(db => db.JobDailyStats.Where(s => s.JobKey == "R").ToListAsync());
        Assert.DoesNotContain(stats, s => s.Date == today.AddDays(-400));
        var yesterdayStat = Assert.Single(stats, s => s.Date == DateOnly.FromDateTime(yesterday.StartedAt.UtcDateTime));
        Assert.Equal((1, 120), (yesterdayStat.Succeeded, yesterdayStat.MaxMs));
        var partitions = await node.DbAsync(db => db.Database.SqlQuery<string>(
            $"SELECT relname AS \"Value\" FROM pg_class WHERE relname = {"job_runs_p" + oldDay.ToString("yyyyMMdd", null)}").ToListAsync());
        Assert.Empty(partitions);
    }

    private static JobRun NewRun(string jobKey, JobRunStatus status, DateTimeOffset startedAt, DateTimeOffset? deadline = null, int durationMs = 10) => new()
    {
        JobKey = jobKey,
        Node = "test",
        Status = status,
        StartedAt = startedAt,
        FinishedAt = status == JobRunStatus.Running ? null : startedAt.AddMilliseconds(durationMs),
        DurationMs = status == JobRunStatus.Running ? null : durationMs,
        DeadlineAt = deadline ?? startedAt.AddMinutes(5),
        CorrelationId = "test",
    };
}
