using ModeSync.Infrastructure.Calendar;

namespace ModeSync.Jobs;

/// <summary>Щохвилини: зміни подій і справ ModeSync — у Google Calendar підключених користувачів.</summary>
public sealed class GoogleCalendarSyncJob(GoogleCalendarSync sync) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var changed = await sync.RunAsync(cancellationToken);
        run.Metric("google_calendar_changes", changed);
        run.Summary = $"{changed} Google Calendar changes";
    }
}
