using Microsoft.Extensions.Logging.Abstractions;
using ModeSync.Domain.Jobs;
using ModeSync.Jobs;

namespace ModeSync.Tests.Unit.Jobs;

public class JobRunContextTests
{
    private static JobRunContext NewRun() =>
        new(Guid.CreateVersion7(), DateTimeOffset.UtcNow, "corr", NullLogger.Instance, TimeProvider.System);

    [Fact]
    public void Exception_means_failed()
    {
        var run = NewRun();
        run.Info("ok");

        Assert.Equal(JobRunStatus.Failed, run.DecideStatus(new InvalidOperationException(), cancelled: false));
    }

    [Fact]
    public void Cancellation_without_error_means_cancelled() =>
        Assert.Equal(JobRunStatus.Cancelled, NewRun().DecideStatus(null, cancelled: true));

    [Fact]
    public void Warning_means_succeeded_with_warnings()
    {
        var run = NewRun();
        run.Warn("source returned 429");

        Assert.Equal(JobRunStatus.SucceededWithWarnings, run.DecideStatus(null, cancelled: false));
    }

    [Fact]
    public void Failed_item_means_succeeded_with_warnings()
    {
        var run = NewRun();
        run.ItemSucceeded(9);
        run.ItemFailed();

        Assert.Equal(JobRunStatus.SucceededWithWarnings, run.DecideStatus(null, cancelled: false));
    }

    [Fact]
    public void Clean_run_means_succeeded()
    {
        var run = NewRun();
        run.Info("done");
        run.ItemSucceeded(3);

        Assert.Equal(JobRunStatus.Succeeded, run.DecideStatus(null, cancelled: false));
    }

    [Fact]
    public void Log_over_500_entries_is_collapsed_into_one_summary_line()
    {
        var run = NewRun();
        for (var i = 0; i < 600; i++)
        {
            run.Info($"item {i}");
        }

        run.Warn("late warning");

        var entries = run.LogEntries();
        Assert.Equal(JobRunContext.MaxLogEntries, entries.Count);
        Assert.Equal("item 498", entries[^2].Message);
        Assert.Contains("102 more similar entries", entries[^1].Message, StringComparison.Ordinal);
        Assert.Equal(JobLogLevel.Warn, entries[^1].Level);
        Assert.Equal(1, run.WarningsCount);
    }

    [Fact]
    public void Short_log_is_kept_as_is()
    {
        var run = NewRun();
        run.Info("a", new { location_id = "x" });
        run.Error("b");

        var entries = run.LogEntries();
        Assert.Equal(["a", "b"], entries.Select(e => e.Message));
        Assert.Equal("""{"location_id":"x"}""", entries[0].Data);
    }
}
