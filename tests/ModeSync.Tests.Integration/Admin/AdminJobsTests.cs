using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Jobs;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;
using JobRunStatus = ModeSync.Domain.Jobs.JobRunStatus;

namespace ModeSync.Tests.Integration.Admin;

public sealed class AdminJobsTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "admin_jobs_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retry_creates_a_run_with_retry_trigger_link_to_the_previous_and_who_started_it()
    {
        var (admin, adminId) = await AdminAsync();
        var failed = Run("HeartbeatJob", JobRunStatus.Failed, DateTimeOffset.UtcNow.AddMinutes(-5));
        await DbAsync(db => { db.JobRuns.Add(failed); return db.SaveChangesAsync(Ct); });

        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/admin/job-runs/{failed.Id}/retry", null, Ct)).StatusCode);

        var retry = await WaitAsync(db => db.JobRuns.AsNoTracking().SingleOrDefaultAsync(r => r.RetryOfRunId == failed.Id && r.Status != JobRunStatus.Running, Ct));
        Assert.Equal((JobRunTrigger.Retry, adminId, 2, JobRunStatus.Succeeded), (retry.Trigger, retry.TriggeredBy, retry.Attempt, retry.Status));
        var details = await admin.GetFromJsonAsync<JsonElement>($"/admin/job-runs/{retry.Id}", Ct);
        Assert.Equal(retry.CorrelationId, details.GetProperty("correlation_id").GetString());
        var audit = await DbAsync(db => db.AdminAuditLogs.AnyAsync(a => a.Action == "job.retry" && a.AdminId == adminId, Ct));
        Assert.True(audit);
    }

    [Fact]
    public async Task Runs_filter_by_job_status_and_period_and_jobs_can_be_paused()
    {
        var (admin, _) = await AdminAsync();
        var now = DateTimeOffset.UtcNow;
        await DbAsync(db =>
        {
            db.JobRuns.AddRange(
                Run("FilterJob", JobRunStatus.Failed, now.AddHours(-3)),
                Run("FilterJob", JobRunStatus.Failed, now.AddMinutes(-30)),
                Run("FilterJob", JobRunStatus.Succeeded, now.AddMinutes(-20)),
                Run("OtherJob", JobRunStatus.Failed, now.AddMinutes(-10)));
            return db.SaveChangesAsync(Ct);
        });

        var from = Uri.EscapeDataString(now.AddHours(-1).ToString("O"));
        var page = await admin.GetFromJsonAsync<JsonElement>($"/admin/job-runs?job_key=FilterJob&status=FAILED&from={from}", Ct);

        Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("/admin/jobs/HeartbeatJob/pause", null, Ct)).StatusCode);
        var jobs = await admin.GetFromJsonAsync<JsonElement>("/admin/jobs", Ct);
        Assert.True(jobs.EnumerateArray().Single(j => j.GetProperty("key").GetString() == "HeartbeatJob").GetProperty("paused").GetBoolean());
        await admin.PostAsync("/admin/jobs/HeartbeatJob/resume", null, Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/admin/jobs/NoSuchJob/trigger", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Three_failures_in_a_row_give_one_admin_alert_per_30_minutes()
    {
        var (admin, _) = await AdminAsync();
        var now = DateTimeOffset.UtcNow;
        await DbAsync(db =>
        {
            db.JobRuns.AddRange(
                Run("BrokenJob", JobRunStatus.Failed, now.AddMinutes(-3)),
                Run("BrokenJob", JobRunStatus.Failed, now.AddMinutes(-2)),
                Run("BrokenJob", JobRunStatus.Failed, now.AddMinutes(-1)),
                Run("FlakyJob", JobRunStatus.Failed, now.AddMinutes(-3)),
                Run("FlakyJob", JobRunStatus.Succeeded, now.AddMinutes(-2)),
                Run("FlakyJob", JobRunStatus.Failed, now.AddMinutes(-1)));
            return db.SaveChangesAsync(Ct);
        });

        await DbAsync(db => AdminAlerts.JobsAsync(db, now, Ct));
        await DbAsync(db => AdminAlerts.JobsAsync(db, now.AddMinutes(5), Ct));

        var titles = (await admin.GetFromJsonAsync<JsonElement>("/notifications", Ct)).EnumerateArray().Select(n => n.GetProperty("title").GetString());
        Assert.Equal(["BrokenJob: 3 failures in a row"], titles);
    }

    private static JobRun Run(string key, JobRunStatus status, DateTimeOffset at) => new()
    {
        JobKey = key,
        Node = "test",
        Status = status,
        StartedAt = at,
        FinishedAt = at.AddSeconds(1),
        DurationMs = 1000,
        DeadlineAt = at.AddMinutes(5),
        ErrorMessage = status == JobRunStatus.Failed ? "boom" : null,
        CorrelationId = Guid.NewGuid().ToString("N"),
    };

    private async Task<(HttpClient Client, Guid Id)> AdminAsync()
    {
        var client = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        return (client, (await client.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("id").GetGuid());
    }

    private async Task<T> WaitAsync<T>(Func<ModeSyncDbContext, Task<T?>> query)
        where T : class
    {
        for (var i = 0; i < 150; i++)
        {
            if (await DbAsync(query) is { } found)
            {
                return found;
            }

            await Task.Delay(200, Ct);
        }

        throw new TimeoutException();
    }

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    public void Dispose() => api.Dispose();
}
