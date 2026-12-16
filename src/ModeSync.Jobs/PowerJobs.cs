using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Jobs;

/// <summary>
/// Дешева перевірка змін: один запит <c>last-updated</c> за розкладом (ввечері кожні 10 хв, удень 30, уночі 90).
/// Якщо час змінився — позначає активні території до завантаження й одразу їх синхронізує.
/// </summary>
public sealed class PowerChangeCheckJob(ModeSyncDbContext db, PowerScheduleSync sync, IOptions<AlertsEnergyOptions> options, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        try
        {
            await CheckAsync(run, cancellationToken);
        }
        finally
        {
            PowerMetrics.Report(run, sync);
        }
    }

    private async Task CheckAsync(JobRunContext run, CancellationToken ct)
    {
        if (!sync.Client.Configured)
        {
            run.Summary = "alerts.energy token is not configured";
            return;
        }

        var active = db.PowerSources.Where(s => s.Type == PowerSourceType.AlertsEnergy && db.Locations.Any(l => l.PowerSourceId == s.Id));
        if (!await active.AnyAsync(ct))
        {
            run.Summary = "No locations use alerts.energy";
            return;
        }

        var now = time.GetUtcNow();
        var state = await sync.Client.StateAsync(ct);
        if (PowerBudgetPlanner.SkipCheck(state.QuotaResetsAt > now ? state.QuotaRemaining : null, options.Value.DailyLimit, LocalTime.TimeOf(now, AlertsEnergyClient.Kyiv)))
        {
            run.Info("Economy mode: less than 15% of the daily quota left, checking only in the evening");
            run.Summary = "Skipped (economy mode)";
            return;
        }

        var response = await sync.Client.LastUpdatedAsync(ct);
        if (response.Outcome != AeOutcome.Ok)
        {
            run.Warn($"last-updated: {response.Outcome} {response.Error}");
            run.Summary = $"Check failed: {response.Outcome}";
            return;
        }

        var marker = response.Body?.Updated ?? "";
        if (marker == state.Marker)
        {
            run.Summary = "No changes";
        }
        else
        {
            await active.ExecuteUpdateAsync(s => s.SetProperty(p => p.SyncRequestedAt, now), ct);
            await db.Integrations.Where(i => i.Key == state.Key).ExecuteUpdateAsync(s => s.SetProperty(i => i.Marker, marker), ct);
            run.Info($"Schedules updated at {marker}");
        }

        foreach (var problem in await sync.SyncDueAsync(ct))
        {
            run.Warn(problem);
        }

        run.Summary ??= $"Updated, {sync.Changes} schedule changes";
    }
}

/// <summary>Кожні 5 хв дозавантажує території, які перевірка позначила, але не встигла (бюджет, пауза, частий повтор).</summary>
public sealed class PowerScheduleSyncJob(PowerScheduleSync sync) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        foreach (var problem in await sync.SyncDueAsync(cancellationToken))
        {
            run.Warn(problem);
        }

        PowerMetrics.Report(run, sync);
        run.Summary = $"{sync.Client.Requests} requests, {sync.Changes} schedule changes";
    }
}

/// <summary>
/// Кожні 5 хв оновлює кастомні джерела, яким настав час (сторінки громад, адаптери). Збій одного джерела
/// не зупиняє інші: він лише в журналі запуску, а після трьох поспіль джерело стає <c>FAILING</c>.
/// Також попереджає, якщо графік активного джерела підозріло довго не змінювався.
/// </summary>
public sealed class CustomPowerSourceSyncJob(ModeSyncDbContext db, CustomSourceSync sync, TimeProvider time) : TrackedJob
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(3);

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var due = await sync.DueAsync(cancellationToken);
        run.ItemsTotal = due.Count;
        var changes = 0;
        foreach (var source in due)
        {
            try
            {
                changes += await sync.SyncAsync(source, cancellationToken);
                run.ItemSucceeded();
            }
            catch (PowerSourceException e)
            {
                run.Error(e.Message, new { power_source_id = source.Id, failures = source.ConsecutiveFailures, status = source.Status.ToString() });
                run.ItemFailed();
            }
        }

        var staleSince = time.GetUtcNow() - StaleAfter;
        var stale = await db.PowerSources
            .Where(s => s.Status != PowerSourceStatus.Disabled && s.LastSyncedAt != null && (s.LastChangedAt ?? s.CreatedAt) < staleSince
                && db.Locations.Any(l => l.PowerSourceId == s.Id))
            .Select(s => new { s.Id, s.Name, s.LastChangedAt })
            .ToListAsync(cancellationToken);
        foreach (var source in stale)
        {
            run.Warn($"Schedule of '{source.Name}' has not changed since {source.LastChangedAt:yyyy-MM-dd}", new { power_source_id = source.Id });
        }

        run.Metric("schedule_changes", changes);
        run.Summary = $"{due.Count} sources checked, {changes} schedule changes, {stale.Count} stale";
    }
}

/// <summary>Щохвилини перемикає <c>current_power_state</c> локацій за збереженими графіками.</summary>
public sealed class PowerStateTickJob(PowerScheduleSync sync) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var changed = await sync.TickAsync(cancellationToken);
        run.Metric("power_state_changes", changed);
        run.Summary = $"{changed} locations changed power state";
    }
}

internal static class PowerMetrics
{
    public static void Report(JobRunContext run, PowerScheduleSync sync)
    {
        var client = sync.Client;
        run.Metric("alerts_energy_requests", client.Requests);
        run.Metric("rate_limited", client.RateLimited);
        run.Metric("schedule_changes", sync.Changes);
    }
}
