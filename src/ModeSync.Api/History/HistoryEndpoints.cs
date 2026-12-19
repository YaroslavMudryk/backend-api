using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.History;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.History;

public sealed record PowerHistoryPeriod(DateTimeOffset StartedAt, DateTimeOffset? EndedAt, PowerChangeSource Source);

public sealed record AlertHistoryPeriod(DateTimeOffset StartedAt, DateTimeOffset? EndedAt, AlertState Level);

/// <param name="Days">Кожен день вікна (локальний час): хвилин без світла і скільки відключень почалось.</param>
/// <param name="Hours">24 значення: хвилин без світла на кожну годину доби за вікно.</param>
/// <param name="Periods">Відключення від найновішого; <c>ended_at</c> = null — триває.</param>
public sealed record PowerHistoryResponse(HistorySummary Summary, List<HistoryDay> Days, int[] Hours, List<PowerHistoryPeriod> Periods);

/// <param name="RegionSet">Чи вибрано регіон тривог для локації (без нього історія порожня).</param>
/// <param name="RedCount">Тривог з червоним рівнем (решта — лише жовтий).</param>
public sealed record AlertHistoryResponse(
    bool RegionSet, HistorySummary Summary, int RedCount, int YellowCount, List<HistoryDay> Days, int[] Hours, List<AlertHistoryPeriod> Periods);

/// <summary>Історія та статистика світла й тривог локації за 7 / 30 / 90 днів; бачить будь-який учасник.</summary>
public static class HistoryEndpoints
{
    public static void MapHistoryEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/locations/{id:guid}/history").WithTags("History");
        group.MapGet("/power", Power);
        group.MapGet("/alerts", Alerts);
    }

    private static async Task<PowerHistoryResponse> Power(Guid id, int? days, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (location, window, now, zone) = await WindowAsync(id, days, db, me, time, ct);
        var from = HistoryStats.WindowStart(window, now, zone);
        var rows = await db.PowerStateChanges.AsNoTracking()
            .Where(c => c.LocationId == location.Id && c.State == PowerState.Off && (c.EndedAt == null || c.EndedAt > from))
            .Select(c => new HistoryPeriod<PowerChangeSource>(c.StartedAt, c.EndedAt, c.Source)).ToListAsync(ct);
        var periods = HistoryStats.Merge(rows, (first, _) => first);
        var stats = HistoryStats.Build(periods, window, now, zone);
        return new PowerHistoryResponse(stats.Summary, stats.Days, stats.Hours,
            [.. periods.OrderByDescending(p => p.Start).Select(p => new PowerHistoryPeriod(p.Start, p.End, p.Tag))]);
    }

    private static async Task<AlertHistoryResponse> Alerts(Guid id, int? days, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (location, window, now, zone) = await WindowAsync(id, days, db, me, time, ct);
        var from = HistoryStats.WindowStart(window, now, zone);
        var uid = AirAlertRules.Uid(location.RegionId);
        var rows = uid is null ? [] : await db.AirAlertPeriods.AsNoTracking()
            .Where(p => p.RegionUid == uid && (p.EndedAt == null || p.EndedAt > from))
            .Select(p => new HistoryPeriod<AlertState>(p.StartedAt, p.EndedAt, p.Level)).ToListAsync(ct);
        var periods = HistoryStats.Merge(rows, (a, b) => a == AlertState.AirAlert || b == AlertState.AirAlert ? AlertState.AirAlert : AlertState.YellowAlert);
        var stats = HistoryStats.Build(periods, window, now, zone);
        var inWindow = periods.Where(p => (p.End ?? now) > from).ToList();
        var red = inWindow.Count(p => p.Tag == AlertState.AirAlert);
        return new AlertHistoryResponse(uid is not null, stats.Summary, red, inWindow.Count - red, stats.Days, stats.Hours,
            [.. periods.OrderByDescending(p => p.Start).Select(p => new AlertHistoryPeriod(p.Start, p.End, p.Tag))]);
    }

    private static async Task<(Location Location, int Days, DateTimeOffset Now, TimeZoneInfo Zone)> WindowAsync(
        Guid id, int? days, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var window = days ?? 30;
        if (window is not (7 or 30 or 90))
        {
            throw LocationAccess.Invalid("days", "must_be_7_30_or_90");
        }

        var location = (await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct)).Location;
        return (location, window, time.GetUtcNow(), LocalTime.Zone(location.TimeZone));
    }
}
