using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Jobs;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Jobs;
using Quartz;

using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Api.Admin;

public sealed record LastRunInfo(Guid Id, JobRunStatus Status, DateTimeOffset StartedAt, int? DurationMs, string? Summary);

/// <param name="SuccessRate24h">Частка SUCCEEDED і SUCCEEDED_WITH_WARNINGS серед завершених за 24 год; <c>null</c> — запусків не було.</param>
public sealed record AdminJobResponse(
    string Key, IReadOnlyList<string> Schedules, bool Paused, DateTimeOffset? NextRunAt, LastRunInfo? LastRun, int Runs24h, int Failed24h, double? SuccessRate24h);

public sealed record JobRunListItem(
    Guid Id, string JobKey, JobRunTrigger Trigger, Guid? TriggeredBy, int Attempt, Guid? RetryOfRunId, JobRunStatus Status, DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt, int? DurationMs, int ItemsTotal, int ItemsSucceeded, int ItemsWarned, int ItemsFailed, int ItemsSkipped,
    int WarningsCount, int ErrorsCount, string? Summary);

public sealed record JobRunDetails(
    JobRunListItem Run, string Node, DateTimeOffset DeadlineAt, string? Metrics, string? ErrorType, string? ErrorMessage, string? StackTrace, string CorrelationId);

public sealed record JobRunLogLine(DateTimeOffset At, JobLogLevel Level, string Message, string? Data);

public sealed record JobRunsPage(IReadOnlyList<JobRunListItem> Items, DateTimeOffset? NextBefore);

public sealed record JobRunStarted(string JobKey, string Message);

/// <summary>Фонові задачі: список зі станом, журнал запусків, деталі й кроки запуску, ручний запуск, повтор, пауза.</summary>
public static class AdminJobs
{
    public static void MapAdminJobs(this RouteGroupBuilder admin)
    {
        var jobs = admin.MapGroup("/jobs").WithTags("Admin: jobs");
        jobs.MapGet("/", List);
        jobs.MapGet("/{key}/stats", Stats);
        jobs.MapPost("/{key}/trigger", Trigger);
        jobs.MapPost("/{key}/pause", Pause);
        jobs.MapPost("/{key}/resume", Resume);
        var runs = admin.MapGroup("/job-runs").WithTags("Admin: jobs");
        runs.MapGet("/", Runs);
        runs.MapGet("/{id:guid}", Run);
        runs.MapGet("/{id:guid}/log", Log);
        runs.MapPost("/{id:guid}/retry", Retry);
    }

    private static async Task<List<AdminJobResponse>> List(ISchedulerFactory factory, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var scheduler = await factory.GetScheduler(ct);
        var since = time.GetUtcNow().AddDays(-1);
        var day = await db.JobRuns.AsNoTracking().Where(r => r.StartedAt >= since && r.Status != JobRunStatus.Running)
            .GroupBy(r => r.JobKey)
            .Select(g => new
            {
                g.Key,
                Total = g.Count(r => r.Status != JobRunStatus.Skipped),
                Ok = g.Count(r => r.Status == JobRunStatus.Succeeded || r.Status == JobRunStatus.SucceededWithWarnings),
                Failed = g.Count(r => r.Status == JobRunStatus.Failed || r.Status == JobRunStatus.Abandoned),
            })
            .ToDictionaryAsync(x => x.Key, ct);
        var result = new List<AdminJobResponse>();
        foreach (var key in (await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), ct)).OrderBy(k => k.Name))
        {
            var triggers = await scheduler.GetTriggersOfJob(key, ct);
            var states = new List<TriggerState>();
            foreach (var t in triggers)
            {
                states.Add(await scheduler.GetTriggerState(t.Key, ct));
            }

            var last = await db.JobRuns.AsNoTracking().Where(r => r.JobKey == key.Name).OrderByDescending(r => r.StartedAt)
                .Select(r => new LastRunInfo(r.Id, r.Status, r.StartedAt, r.DurationMs, r.Summary)).FirstOrDefaultAsync(ct);
            var stats = day.GetValueOrDefault(key.Name);
            result.Add(new(
                key.Name,
                [.. triggers.OfType<ICronTrigger>().Select(t => $"{t.CronExpressionString} {t.TimeZone.Id}")],
                states.Count > 0 && states.All(s => s == TriggerState.Paused),
                triggers.Select(t => t.NextFireTimeUtc).Where(t => t.HasValue).Min(),
                last,
                stats?.Total ?? 0,
                stats?.Failed ?? 0,
                stats is { Total: > 0 } s ? Math.Round((double)s.Ok / s.Total, 3) : null));
        }

        return result;
    }

    /// <summary>Добова статистика за 30 днів: кількість за статусами й тривалість p50 / p95 / max.</summary>
    private static Task<List<JobDailyStat>> Stats(string key, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var from = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-30);
        return db.JobDailyStats.AsNoTracking().Where(s => s.JobKey == key && s.Date >= from).OrderBy(s => s.Date).ToListAsync(ct);
    }

    /// <summary>Фільтри: задача, статус, період; сторінки від нових до старих за <c>before</c>.</summary>
    private static async Task<JobRunsPage> Runs(
        [FromQuery(Name = "job_key")] string? jobKey, string? status, DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset? before, int? limit, ModeSyncDbContext db, CancellationToken ct)
    {
        var size = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.JobRuns.AsNoTracking();
        query = jobKey is null ? query : query.Where(r => r.JobKey == jobKey);
        if (status is not null)
        {
            // Як у JSON: FAILED, SUCCEEDED_WITH_WARNINGS…
            var parsed = Enum.TryParse<JobRunStatus>(status.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var st)
                ? st : throw LocationAccess.Invalid("status", "invalid");
            query = query.Where(r => r.Status == parsed);
        }

        query = from is null ? query : query.Where(r => r.StartedAt >= from);
        query = to is null ? query : query.Where(r => r.StartedAt < to);
        query = before is null ? query : query.Where(r => r.StartedAt < before);
        var items = await query.OrderByDescending(r => r.StartedAt).Take(size + 1).ToListAsync(ct);
        return new([.. items.Take(size).Select(Item)], items.Count > size ? items[size - 1].StartedAt : null);
    }

    private static async Task<JobRunDetails> Run(Guid id, ModeSyncDbContext db, CancellationToken ct)
    {
        var r = await FindAsync(db, id, ct);
        return new(Item(r), r.Node, r.DeadlineAt, r.Metrics, r.ErrorType, r.ErrorMessage, r.StackTrace, r.CorrelationId);
    }

    private static async Task<List<JobRunLogLine>> Log(Guid id, ModeSyncDbContext db, CancellationToken ct)
    {
        await FindAsync(db, id, ct);
        return await db.JobRunLogEntries.AsNoTracking().Where(l => l.JobRunId == id).OrderBy(l => l.Id)
            .Select(l => new JobRunLogLine(l.At, l.Level, l.Message, l.Data)).ToListAsync(ct);
    }

    /// <summary>Новий запуск з <c>trigger = RETRY</c>, посиланням на цей і номером спроби; хто повторив — у запуску й журналі адміна.</summary>
    private static async Task<IResult> Retry(Guid id, ISchedulerFactory factory, ModeSyncDbContext db, CurrentUser me, IAuditLog audit, CancellationToken ct)
    {
        var run = await FindAsync(db, id, ct);
        if (run.Status == JobRunStatus.Running)
        {
            throw new AppException(ErrorKind.Conflict, "job_run_running");
        }

        await StartAsync(factory, run.JobKey, new JobDataMap
        {
            [JobRunListener.TriggeredByKey] = me.UserId!.Value.ToString(),
            [JobRunListener.RetryOfRunIdKey] = run.Id.ToString(),
            [JobRunListener.AttemptKey] = (run.Attempt + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, ct);
        audit.Record("job.retry", null, new { run.JobKey, RetryOf = run.Id }, targetRef: run.JobKey);
        await db.SaveChangesAsync(ct);
        return Results.Accepted(value: new JobRunStarted(run.JobKey, "queued"));
    }

    private static async Task<IResult> Trigger(string key, ISchedulerFactory factory, ModeSyncDbContext db, CurrentUser me, IAuditLog audit, CancellationToken ct)
    {
        await StartAsync(factory, key, new JobDataMap { [JobRunListener.TriggeredByKey] = me.UserId!.Value.ToString() }, ct);
        audit.Record("job.trigger", null, null, targetRef: key);
        await db.SaveChangesAsync(ct);
        return Results.Accepted(value: new JobRunStarted(key, "queued"));
    }

    private static Task<IResult> Pause(string key, ISchedulerFactory factory, ModeSyncDbContext db, IAuditLog audit, CancellationToken ct) =>
        SetPausedAsync(key, true, factory, db, audit, ct);

    private static Task<IResult> Resume(string key, ISchedulerFactory factory, ModeSyncDbContext db, IAuditLog audit, CancellationToken ct) =>
        SetPausedAsync(key, false, factory, db, audit, ct);

    /// <summary>Пауза в Quartz (у БД кластера): жоден вузол не запускає задачу за розкладом, доки її не відновлять.</summary>
    private static async Task<IResult> SetPausedAsync(string key, bool paused, ISchedulerFactory factory, ModeSyncDbContext db, IAuditLog audit, CancellationToken ct)
    {
        var scheduler = await factory.GetScheduler(ct);
        var job = await RequireJobAsync(scheduler, key, ct);
        await (paused ? scheduler.PauseJob(job, ct) : scheduler.ResumeJob(job, ct));
        audit.Record(paused ? "job.pause" : "job.resume", null, null, targetRef: key);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task StartAsync(ISchedulerFactory factory, string key, JobDataMap data, CancellationToken ct)
    {
        var scheduler = await factory.GetScheduler(ct);
        await scheduler.TriggerJob(await RequireJobAsync(scheduler, key, ct), data, ct);
    }

    private static async Task<JobKey> RequireJobAsync(IScheduler scheduler, string key, CancellationToken ct)
    {
        var job = new JobKey(key);
        return await scheduler.Exists(job, ct) ? job : throw new AppException(ErrorKind.NotFound, "job_not_found");
    }

    private static async Task<JobRun> FindAsync(ModeSyncDbContext db, Guid id, CancellationToken ct) =>
        await db.JobRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "job_run_not_found");

    private static JobRunListItem Item(JobRun r) => new(
        r.Id, r.JobKey, r.Trigger, r.TriggeredBy, r.Attempt, r.RetryOfRunId, r.Status, r.StartedAt, r.FinishedAt, r.DurationMs,
        r.ItemsTotal, r.ItemsSucceeded, r.ItemsWarned, r.ItemsFailed, r.ItemsSkipped, r.WarningsCount, r.ErrorsCount, r.Summary);
}
