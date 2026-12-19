using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.History;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Power;

/// <summary>
/// Завантажує графіки територій alerts.energy, нормалізує дні черг і пише <see cref="PowerScheduleChange"/>
/// лише тоді, коли змінився <see cref="PowerScheduleDay.ContentHash"/>.
/// </summary>
public sealed class PowerScheduleSync(ModeSyncDbContext db, AlertsEnergyClient client, TimeProvider time)
{
    /// <summary>До 20 черг на територію; більше сторінок не тягнемо.</summary>
    public const int MaxPages = 2;

    public int Changes { get; private set; }

    /// <summary>Той самий клієнт, що й для синхронізації: його лічильники запитів — метрики задачі.</summary>
    public AlertsEnergyClient Client => client;

    /// <summary>Нове джерело для території або вже наявне (одне на КАТОТТГ).</summary>
    public async Task<PowerSource> SourceAsync(string katottg, CancellationToken ct)
    {
        var source = await db.PowerSources.SingleOrDefaultAsync(s => s.Katottg == katottg, ct);
        if (source is null)
        {
            var name = await db.PowerSettlements.Where(s => s.Katottg == katottg).Select(s => s.Name).FirstOrDefaultAsync(ct);
            source = db.PowerSources.Add(new PowerSource { Type = PowerSourceType.AlertsEnergy, Katottg = katottg, Name = $"alerts.energy: {name ?? katottg}" }).Entity;
            await db.SaveChangesAsync(ct);
        }

        return source;
    }

    public async Task<AeResponse<int>> SyncAsync(PowerSource source, PowerRequestKind kind, CancellationToken ct)
    {
        var rows = new List<AeShutdownRow>();
        AeResponse<List<AeShutdownRow>>? failed = null;
        for (var page = 1; page <= MaxPages; page++)
        {
            var response = await client.ShutdownsAsync(source.Katottg!, page, kind, ct);
            if (response.Outcome != AeOutcome.Ok)
            {
                failed = response;
                break;
            }

            rows.AddRange(response.Body ?? []);
            if (!response.HasNext)
            {
                break;
            }
        }

        var now = time.GetUtcNow();
        if (rows.Count == 0 && failed is not null)
        {
            source.LastError = failed.Error ?? failed.Outcome.ToString();
            await db.SaveChangesAsync(ct);
            return new(failed.Outcome, Error: failed.Error);
        }

        var changes = await StoreAsync(source, rows.SelectMany(r => Normalize(r, source.Id, now)).ToList(), now, ct);
        source.LastError = failed?.Error;
        await db.SaveChangesAsync(ct);
        return new(AeOutcome.Ok, changes, Error: failed?.Error);
    }

    /// <summary>
    /// Зберігає дні графіка джерела: новий день просто додається, змінений за <see cref="PowerScheduleDay.ContentHash"/>
    /// дає <see cref="PowerScheduleChange"/> з diff. Позначає джерело успішно синхронізованим; <c>SaveChanges</c> робить той, хто викликав.
    /// </summary>
    public async Task<int> StoreAsync(PowerSource source, List<PowerScheduleDay> days, DateTimeOffset now, CancellationToken ct)
    {
        var dates = days.Select(d => d.Date).Distinct().ToList();
        var existing = (await db.PowerScheduleDays.Where(d => d.PowerSourceId == source.Id && dates.Contains(d.Date)).ToListAsync(ct))
            .ToDictionary(d => (d.PowerGroup, d.Initiator, d.Date));
        var changes = 0;
        foreach (var day in days)
        {
            if (!existing.TryGetValue((day.PowerGroup, day.Initiator, day.Date), out var old))
            {
                db.PowerScheduleDays.Add(day);
                source.LastChangedAt = now;
                continue;
            }

            old.FetchedAt = now;
            old.SourceUpdatedAt = day.SourceUpdatedAt;
            if (old.ContentHash == day.ContentHash)
            {
                continue;
            }

            var (added, removed) = PowerSchedule.Diff(old.Intervals, day.Intervals);
            db.PowerScheduleChanges.Add(new PowerScheduleChange
            {
                PowerSourceId = source.Id,
                PowerGroup = day.PowerGroup,
                Initiator = day.Initiator,
                Date = day.Date,
                PreviousStatus = old.Status,
                Status = day.Status,
                Added = added,
                Removed = removed,
                CreatedAt = now,
            });
            (old.Status, old.Intervals, old.Hourly, old.KnownMask, old.ContentHash) = (day.Status, day.Intervals, day.Hourly, day.KnownMask, day.ContentHash);
            source.LastChangedAt = now;
            changes++;
        }

        source.LastSyncedAt = now;
        source.LastSuccessAt = now;
        source.Status = PowerSourceStatus.Ok;
        source.ConsecutiveFailures = 0;
        source.LastError = null;
        Changes += changes;
        return changes;
    }

    /// <summary>
    /// Чергові територій, де зміну помітили, а завантажень давно не було: спершу з найбільшою кількістю локацій,
    /// далі найдавніше оновлені. Зупиняється, щойно бюджет чи пауза не дають продовжити.
    /// </summary>
    public async Task<List<string>> SyncDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var notBefore = now - PowerBudgetPlanner.MinResync(LocalTime.TimeOf(now, AlertsEnergyClient.Kyiv));
        var due = await db.PowerSources
            .Where(s => s.Type == PowerSourceType.AlertsEnergy && s.SyncRequestedAt != null
                && (s.LastSyncedAt == null || (s.SyncRequestedAt > s.LastSyncedAt && s.LastSyncedAt <= notBefore)))
            .Select(s => new { Source = s, Locations = db.Locations.Count(l => l.PowerSourceId == s.Id) })
            .Where(x => x.Locations > 0)
            .OrderByDescending(x => x.Locations).ThenBy(x => x.Source.LastSyncedAt)
            .Select(x => x.Source)
            .ToListAsync(ct);
        var problems = new List<string>();
        foreach (var source in due)
        {
            var result = await SyncAsync(source, PowerRequestKind.Sync, ct);
            if (result.Error is not null)
            {
                problems.Add($"{source.Katottg}: {result.Error}");
            }

            if (result.Outcome is AeOutcome.OverBudget or AeOutcome.Paused or AeOutcome.RateLimited or AeOutcome.NotConfigured)
            {
                break;
            }
        }

        return problems;
    }

    /// <summary>Перераховує стан світла локацій за збереженими графіками; повертає кількість змінених.</summary>
    /// <summary>Скільки джерело може не відповідати, поки його локації не перейдуть на ручний режим.</summary>
    public static readonly TimeSpan FallbackAfter = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Перемикає стан світла локацій за графіками. Локація, чиє джерело з помилкою довше за <see cref="FallbackAfter"/>,
    /// переходить на ручний режим (<see cref="Location.PowerScheduleUnavailable"/>) і повертається, щойно джерело відповість.
    /// </summary>
    public async Task<int> TickAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var kyivNow = TimeZoneInfo.ConvertTime(now, AlertsEnergyClient.Kyiv);
        var today = DateOnly.FromDateTime(kyivNow.DateTime);
        var minute = (kyivNow.Hour * 60) + kyivNow.Minute;
        var locations = await db.Locations.Where(l => l.PowerSourceId != null && l.PowerGroup != null).ToListAsync(ct);
        var days = await db.PowerScheduleDays.AsNoTracking().Where(d => d.Date == today).ToListAsync(ct);
        var downSince = now - FallbackAfter;
        var down = await db.PowerSources.AsNoTracking()
            .Where(s => s.LastError != null && (s.LastSuccessAt ?? s.CreatedAt) < downSince)
            .Select(s => s.Id)
            .ToListAsync(ct);
        await db.Locations.Where(l => l.PowerScheduleUnavailable && (l.PowerSourceId == null || l.PowerGroup == null))
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.PowerScheduleUnavailable, false), ct);
        var changed = new List<(Location Location, PowerState Previous)>();
        foreach (var location in locations)
        {
            location.PowerScheduleUnavailable = down.Contains(location.PowerSourceId!.Value);
            if (location.PowerScheduleUnavailable || location.PowerStateManualUntil > now)
            {
                continue;
            }

            location.PowerStateManualUntil = null;
            var state = StateOf(location, days);
            if (location.CurrentPowerState != state.At(minute))
            {
                changed.Add((location, location.CurrentPowerState));
                location.CurrentPowerState = state.At(minute);
                location.PowerStateChangedAt = now;
                await PowerHistory.RecordAsync(db, location, PowerChangeSource.Schedule, now, ct);
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var (location, previous) in changed)
        {
            await PowerNotifications.StateAsync(db, location, previous, null, now, ct);
        }

        await PowerNotifications.SchedulesAsync(db, today, now, ct);
        return changed.Count;
    }

    public static PowerScheduleDay? DayFor(Location location, IEnumerable<PowerScheduleDay> days) => days.FirstOrDefault(d =>
        d.PowerSourceId == location.PowerSourceId && d.PowerGroup == location.PowerGroup && (location.PowerInitiator is null || d.Initiator == location.PowerInitiator));

    private static (Func<int, PowerState> At, PowerScheduleDay? Day) StateOf(Location location, List<PowerScheduleDay> days)
    {
        var day = DayFor(location, days);
        return (minute => PowerSchedule.StateAt(day, minute), day);
    }

    /// <summary>День з повністю відомим графіком: кастомні сторінки й ручне введення.</summary>
    public static PowerScheduleDay FullDay(Guid sourceId, string group, DateOnly date, List<OutageInterval> intervals, DateTimeOffset now)
    {
        var status = intervals.Count > 0 ? "ScheduleApplies" : "NoShutdowns";
        var known = Enumerable.Repeat(true, 48).ToArray();
        return new PowerScheduleDay
        {
            PowerSourceId = sourceId,
            PowerGroup = group,
            Date = date,
            Status = status,
            Intervals = intervals,
            KnownMask = known,
            ContentHash = PowerSchedule.Hash(status, intervals, known),
            FetchedAt = now,
        };
    }

    /// <summary>Рядок черги в дні сьогодні/завтра: точні інтервали, якщо є, інакше з погодинного масиву.</summary>
    public static IEnumerable<PowerScheduleDay> Normalize(AeShutdownRow row, Guid sourceId, DateTimeOffset now)
    {
        var updated = DateTimeOffset.TryParse(row.Updated, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var u) ? u : (DateTimeOffset?)null;
        foreach (var (date, status, hours, intervals, published) in (ValueTuple<string?, string?, int[]?, List<AeInterval>?, AePublished?>[])[
            (row.TodayDate, row.TodayStatus, row.Today, row.TodayIntervals, row.TodayPublishedSchedule),
            (row.TomorrowDate, row.TomorrowStatus, row.Tomorrow, row.TomorrowIntervals, row.TomorrowPublishedSchedule)])
        {
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                continue;
            }

            var dayStatus = status ?? published?.Status ?? "WaitingForSchedule";
            var full = hours is { Length: 24 };
            var hourly = full ? hours! : published?.Hours ?? [];
            var list = full
                ? intervals is not null ? Map(intervals) : PowerSchedule.FromHourly(hours!)
                : published?.Intervals is { } pi ? Map(pi)
                : [.. PowerSchedule.FromHourly(published?.Hours ?? []), .. PowerSchedule.FromHourly(published?.Possible ?? [], OutageKind.Possible)];
            var known = full || (published?.Hours is { Length: > 0 } && published.Known is null) || (published is null && dayStatus == "NoShutdowns")
                ? Enumerable.Repeat(true, 48).ToArray()
                : published?.Known is { Length: 48 } k ? k.Select(x => x == 1).ToArray() : new bool[48];
            yield return new PowerScheduleDay
            {
                PowerSourceId = sourceId,
                PowerGroup = row.Queue,
                Initiator = row.Initiator ?? "",
                Date = day,
                Status = dayStatus,
                Intervals = list,
                Hourly = hourly,
                KnownMask = known,
                ContentHash = PowerSchedule.Hash(dayStatus, list, known),
                SourceUpdatedAt = updated,
                FetchedAt = now,
            };
        }
    }

    private static List<OutageInterval> Map(IEnumerable<AeInterval> intervals) =>
        intervals.Select(i => new OutageInterval(i.Start, i.End, i.Kind == "possible" ? OutageKind.Possible : OutageKind.Definite)).ToList();
}
