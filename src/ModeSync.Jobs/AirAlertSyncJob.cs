using Microsoft.Extensions.Options;
using ModeSync.Infrastructure.Alerts;

namespace ModeSync.Jobs;

/// <summary>
/// Раз на хвилину; усередині — кілька опитувань alerts.in.ua з паузою (за замовчуванням 6 по 10 с), тож зміна тривоги
/// доходить до локацій за ≤15 с, а в журналі — один запуск на хвилину замість шести.
/// </summary>
public sealed class AirAlertSyncJob(AirAlertSync sync, IOptions<AlertsInUaOptions> options, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        if (!sync.Configured)
        {
            run.Summary = "alerts.in.ua token is not configured";
            return;
        }

        var o = options.Value;
        var (requests, changed, events) = (0, 0, 0);
        for (var i = 0; i < o.PollsPerRun; i++)
        {
            if (i > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(o.PollIntervalSeconds), time, cancellationToken);
            }

            var poll = await sync.PollAsync(cancellationToken);
            requests += poll.Requested ? 1 : 0;
            changed += poll.LocationsUpdated;
            events += poll.Events;
            if (poll.Error is not null)
            {
                run.Warn($"alerts.in.ua: {poll.Error}");
            }
        }

        run.Metric("alerts_in_ua_requests", requests);
        run.Metric("locations_updated", changed);
        run.Metric("alert_events", events);
        run.Summary = $"{requests} requests, {changed} locations updated, {events} events";
    }
}
