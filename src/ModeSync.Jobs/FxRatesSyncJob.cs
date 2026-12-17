using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Rates;

namespace ModeSync.Jobs;

/// <summary>Кожні 15 хв: курси НБУ, ПриватБанку й Монобанку. Збій одного джерела — попередження, решта зберігаються.
/// Потім — сповіщення про різку зміну курсу (<see cref="FxChangeNotifier"/>).</summary>
public sealed class FxRatesSyncJob(FxRatesSync sync, ModeSyncDbContext db, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var results = await sync.SyncAsync(cancellationToken);
        run.ItemsTotal = results.Count;
        foreach (var result in results)
        {
            run.Metric($"{result.Integration}_rates", result.Rates);
            if (result.Error is null)
            {
                run.ItemSucceeded();
            }
            else
            {
                run.Warn($"{result.Integration}: {result.Error}");
                run.ItemWarned();
            }
        }

        run.Metric("fx_change_notifications", await FxChangeNotifier.NotifyAsync(db, time.GetUtcNow(), cancellationToken));
        run.Summary = string.Join(", ", results.Select(r => $"{r.Integration} {(r.Error is null ? r.Rates.ToString(System.Globalization.CultureInfo.InvariantCulture) : "failed")}"));
    }
}
