using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Api.Power;

public sealed record SettlementResponse(string Katottg, string Name, string FullName, string? Region);

public sealed record PowerQueueResponse(string Queue, string? Initiator);

public sealed record LocationPowerRequest(string? Katottg = null, string? Group = null, string? Initiator = null, Guid? PowerSourceId = null);

public sealed record AttributionResponse(string Name, string Url);

public sealed record PowerScheduleResponse(
    PowerState State,
    Guid? PowerSourceId,
    string? SourceName,
    string? Group,
    string? Initiator,
    DateOnly Date,
    string? Status,
    IReadOnlyList<OutageInterval> Intervals,
    IReadOnlyList<bool> KnownMask,
    DateTimeOffset? SourceUpdatedAt,
    DateTimeOffset? FetchedAt,
    AttributionResponse? Attribution);

/// <summary>
/// Налаштування світла локації: пошук населеного пункту й черги alerts.energy (кеш у БД назавжди, запити з резерву на налаштування)
/// і графік черги на сьогодні чи завтра.
/// </summary>
public static partial class PowerEndpoints
{
    public static void MapPowerEndpoints(this RouteGroupBuilder api)
    {
        var power = api.MapGroup("/power").WithTags("Power");
        power.MapGet("/settlements", Search).RequireRateLimiting("power_setup");
        power.MapGet("/territories/{katottg}/queues", Queues).RequireRateLimiting("power_setup");

        var locations = api.MapGroup("/locations/{id:guid}").WithTags("Power");
        locations.MapPut("/power", SetLocationPower);
        locations.MapGet("/power-schedule", Schedule);
    }

    /// <summary>Спершу кеш пошуків; лише новий рядок іде до alerts.energy.</summary>
    private static async Task<List<SettlementResponse>> Search(string? q, ModeSyncDbContext db, AlertsEnergyClient client, TimeProvider time, CancellationToken ct)
    {
        var query = (q ?? "").Trim().ToLowerInvariant();
        if (query.Length is < 2 or > 20)
        {
            throw LocationAccess.Invalid("q", "length:2..20");
        }

        var cached = await db.PowerSettlementSearches.AsNoTracking().SingleOrDefaultAsync(s => s.Query == query, ct);
        if (cached is null)
        {
            var response = await client.SearchSettlementsAsync(query, ct);
            Ensure(response.Outcome);
            var hits = response.Body ?? [];
            // Громада, район і область теж зберігаються: графік часто публікують лише на рівні області (див. ResolveAsync).
            var territories = hits
                .Select(h => (Territory: h.Settlement, Ancestors: h.Ancestors))
                .Concat(hits.SelectMany(h => h.Ancestors ?? []).Select(a => (Territory: a, Ancestors: (List<AeTerritory>?)null)))
                .DistinctBy(t => t.Territory.Katottg).ToList();
            var codes = territories.Select(t => t.Territory.Katottg).ToList();
            var known = await db.PowerSettlements.Where(s => codes.Contains(s.Katottg)).Select(s => s.Katottg).ToListAsync(ct);
            foreach (var (territory, ancestors) in territories.Where(t => !known.Contains(t.Territory.Katottg)))
            {
                db.PowerSettlements.Add(new PowerSettlement
                {
                    Katottg = territory.Katottg,
                    Name = territory.Name,
                    FullName = territory.FullName ?? territory.Name,
                    ParentKatottg = territory.ParentKatottg,
                    Category = territory.Category,
                    Level = territory.Level,
                    AncestorsText = ancestors is { Count: > 0 } a ? string.Join(", ", a.OrderBy(x => x.Level).Select(x => x.FullName ?? x.Name)) : null,
                });
            }

            cached = db.PowerSettlementSearches.Add(new PowerSettlementSearch
            {
                Query = query,
                Katottgs = hits.Select(h => h.Settlement.Katottg).Distinct().ToList(),
                SearchedAt = time.GetUtcNow(),
            }).Entity;
            await db.SaveChangesAsync(ct);
        }

        var settlements = await db.PowerSettlements.AsNoTracking().Where(s => cached.Katottgs.Contains(s.Katottg)).ToListAsync(ct);
        return cached.Katottgs.Select(k => settlements.Single(s => s.Katottg == k))
            .Select(s => new SettlementResponse(s.Katottg, s.Name, s.FullName, s.AncestorsText)).ToList();
    }

    /// <summary>Черги й оператори території: з кешу або одним завантаженням графіка.</summary>
    private static async Task<List<PowerQueueResponse>> Queues(string katottg, PowerScheduleSync sync, ModeSyncDbContext db, CancellationToken ct)
    {
        var source = await ResolveAsync(Katottg(katottg), db, sync, ct);
        var latest = await db.PowerScheduleDays.Where(d => d.PowerSourceId == source.Id).MaxAsync(d => (DateOnly?)d.Date, ct);
        var queues = await db.PowerScheduleDays.Where(d => d.PowerSourceId == source.Id && d.Date == latest)
            .Select(d => new { d.PowerGroup, d.Initiator }).Distinct().ToListAsync(ct);
        return queues.OrderBy(x => x.PowerGroup, StringComparer.Ordinal).ThenBy(x => x.Initiator)
            .Select(x => new PowerQueueResponse(x.PowerGroup, x.Initiator.Length == 0 ? null : x.Initiator)).ToList();
    }

    /// <summary>
    /// Прив'язати локацію до черги: alerts.energy за <c>katottg</c> або кастомне / ручне джерело за <c>power_source_id</c>.
    /// Без обох прибирає графік (лишається ручне перемикання).
    /// </summary>
    private static async Task<PowerScheduleResponse> SetLocationPower(
        Guid id, LocationPowerRequest request, ModeSyncDbContext db, CurrentUser me, PowerScheduleSync sync, TimeProvider time, CancellationToken ct)
    {
        var location = (await LocationAccess.RequireAsync(db, me, id, LocationRole.Editor, ct)).Location;
        if (request.PowerSourceId is { } sourceId)
        {
            var custom = await db.PowerSources.SingleOrDefaultAsync(s => s.Id == sourceId && s.Type != PowerSourceType.AlertsEnergy && (s.IsPublic || s.CreatedBy == me.UserId), ct)
                ?? throw new AppException(ErrorKind.NotFound, "power_source_not_found");
            var group = custom.Type == PowerSourceType.ManualSchedule && string.IsNullOrWhiteSpace(request.Group) ? "manual" : LocationAccess.Name(request.Group, 40, "group");
            (location.PowerSourceId, location.PowerGroup, location.PowerInitiator) = (custom.Id, group, null);
        }
        else if (request.Katottg is null)
        {
            (location.PowerSourceId, location.PowerGroup, location.PowerInitiator) = (null, null, null);
        }
        else
        {
            var source = await ResolveAsync(Katottg(request.Katottg), db, sync, ct);
            var group = LocationAccess.Name(request.Group, 40, "group");
            var initiators = await db.PowerScheduleDays.Where(d => d.PowerSourceId == source.Id && d.PowerGroup == group)
                .Select(d => d.Initiator).Distinct().ToListAsync(ct);
            var initiator = request.Initiator ?? (initiators.Count == 1 ? initiators[0] : null);
            if (initiators.Count == 0)
            {
                throw LocationAccess.Invalid("group", "unknown_queue");
            }

            if (initiator is null || !initiators.Contains(initiator))
            {
                throw LocationAccess.Invalid("initiator", initiators.Count > 1 ? "required_one_of:" + string.Join(',', initiators) : "unknown_initiator");
            }

            (location.PowerSourceId, location.PowerGroup, location.PowerInitiator) = (source.Id, group, initiator.Length == 0 ? null : initiator);
        }

        await db.SaveChangesAsync(ct);
        await sync.TickAsync(ct);
        return await ScheduleAsync(db, location, LocalTime.Today(time.GetUtcNow(), AlertsEnergyClient.Kyiv), ct);
    }

    private static async Task<PowerScheduleResponse> Schedule(Guid id, string? date, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var location = (await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct)).Location;
        var today = LocalTime.Today(time.GetUtcNow(), AlertsEnergyClient.Kyiv);
        var day = (date ?? "today").ToLowerInvariant() switch
        {
            "today" => today,
            "tomorrow" => today.AddDays(1),
            var d when DateOnly.TryParseExact(d, "yyyy-MM-dd", out var parsed) => parsed,
            _ => throw LocationAccess.Invalid("date", "today_tomorrow_or_yyyy_mm_dd"),
        };
        return await ScheduleAsync(db, location, day, ct);
    }

    private static async Task<PowerScheduleResponse> ScheduleAsync(ModeSyncDbContext db, Location location, DateOnly date, CancellationToken ct)
    {
        var source = location.PowerSourceId is { } sourceId ? await db.PowerSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId, ct) : null;
        var day = source is null ? null : PowerScheduleSync.DayFor(location, await db.PowerScheduleDays.AsNoTracking()
            .Where(d => d.PowerSourceId == source.Id && d.PowerGroup == location.PowerGroup && d.Date == date).ToListAsync(ct));
        return new PowerScheduleResponse(
            location.CurrentPowerState,
            source?.Id,
            source?.Name,
            location.PowerGroup,
            location.PowerInitiator,
            date,
            day?.Status,
            day?.Intervals ?? [],
            day?.KnownMask ?? [],
            day?.SourceUpdatedAt,
            day?.FetchedAt,
            source?.Type == PowerSourceType.AlertsEnergy ? new AttributionResponse(AlertsEnergyClient.Attribution, AlertsEnergyClient.AttributionUrl) : null);
    }

    /// <summary>Перша прив'язка території завантажує її графік із резерву на налаштування.</summary>
    /// <summary>
    /// Джерело з графіком для населеного пункту: сам пункт, а якщо для нього черг немає — громада, район, область
    /// (обленерго часто публікують черги на всю область, напр. Харківська). Без жодного графіка — джерело самого пункту.
    /// </summary>
    private static async Task<PowerSource> ResolveAsync(string katottg, ModeSyncDbContext db, PowerScheduleSync sync, CancellationToken ct)
    {
        PowerSource? own = null;
        for (string? code = katottg; code is not null;
             code = await db.PowerSettlements.Where(s => s.Katottg == code).Select(s => s.ParentKatottg).FirstOrDefaultAsync(ct))
        {
            var source = await EnsureSyncedAsync(code, sync, ct);
            own ??= source;
            if (await db.PowerScheduleDays.AnyAsync(d => d.PowerSourceId == source.Id, ct))
            {
                return source;
            }
        }

        return own!;
    }

    private static async Task<PowerSource> EnsureSyncedAsync(string katottg, PowerScheduleSync sync, CancellationToken ct)
    {
        var source = await sync.SourceAsync(katottg, ct);
        if (source.LastSyncedAt is null)
        {
            Ensure((await sync.SyncAsync(source, PowerRequestKind.Setup, ct)).Outcome);
        }

        return source;
    }

    private static void Ensure(AeOutcome outcome)
    {
        switch (outcome)
        {
            case AeOutcome.Ok:
                return;
            case AeOutcome.OverBudget or AeOutcome.Paused or AeOutcome.RateLimited:
                throw new AppException(ErrorKind.Unavailable, "power_budget_exhausted");
            default:
                throw new AppException(ErrorKind.Unavailable, "power_provider_unavailable");
        }
    }

    private static string Katottg(string value) =>
        KatottgFormat().IsMatch(value) ? value : throw LocationAccess.Invalid("katottg", "katottg_format");

    [GeneratedRegex("^UA[0-9]{17}$")]
    private static partial Regex KatottgFormat();
}
