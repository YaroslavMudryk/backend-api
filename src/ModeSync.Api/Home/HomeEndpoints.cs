using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Rates;
using ModeSync.Api.Tasks;
using ModeSync.Api.WhatsNew;
using ModeSync.Application;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;
using ModeSync.Infrastructure.Weather;

namespace ModeSync.Api.Home;

public enum HomeView
{
    Active,
    All,
}

/// <summary>Елемент екрана: звідки, клас пріоритету P0–P6, чому він тут і ключ сортування (менший — вище).</summary>
public sealed record HomeItem(string Kind, Guid? LocationId, string PriorityClass, string Reason, long SortKey, string? Title = null, DateTimeOffset? At = null, Guid? TargetId = null);

public sealed record HomeTask(TaskResponse Task, string PriorityClass, string Reason, long SortKey, bool Available);

/// <summary>
/// Стан даних блоку (світло, тривоги, погода): <c>NOT_CONFIGURED</c> — не налаштовано; <c>LOADING</c> — налаштовано, перші дані ще не прийшли;
/// <c>READY</c> — синхронізовано; <c>UNAVAILABLE</c> — джерело не відповідає.
/// </summary>
public enum DataStatus
{
    NotConfigured,
    Loading,
    Ready,
    Unavailable,
}

public sealed record HomeLocationCard(
    Guid Id,
    string Name,
    string? Color,
    string? Icon,
    bool IsActive,
    HomeMode HomeMode,
    bool IsPinned,
    PowerState PowerState,
    DateTimeOffset? PowerNextChangeAt,
    PowerState? PowerNextState,
    AlertState AlertState,
    int TasksToday,
    int TasksOverdue,
    int WhatsNew,
    string PriorityClass,
    long SortKey,
    DataStatus PowerStatus,
    DataStatus AlertStatus);

public sealed record HomeRate(string Currency, FxSource Source, DateOnly RateDate, decimal? Official, decimal? Buy, decimal? Sell, decimal? Cross);

public sealed record HomeTomorrowPower(Guid LocationId, string? Status, IReadOnlyList<OutageInterval> Intervals);

public sealed record HomeResponse(
    HomeView Mode,
    Guid? ActiveLocationId,
    int Badge,
    IReadOnlyList<HomeItem> Safety,
    HomeLocationCard? Active,
    IReadOnlyList<HomeItem> Now,
    IReadOnlyList<HomeTask> MyTasks,
    IReadOnlyList<HomeTask> UnavailableNow,
    IReadOnlyList<HomeLocationCard> OtherLocations,
    IReadOnlyList<HomeLocationCard> Locations,
    IReadOnlyList<HomeItem> Attention,
    WeatherResponse? Weather,
    DataStatus WeatherStatus,
    IReadOnlyList<HomeRate> Rates,
    HomeTomorrowPower? PowerTomorrow,
    IReadOnlyList<TimelineItem> Timeline,
    IReadOnlyList<string> Layout);

/// <summary>
/// <c>GET /home</c>: усе для екрана «Сьогодні» одним запитом, уже згруповане за блоками й класами P0–P6.
/// Приглушені локації не дають банера безпеки, але є в режимі «Усі локації».
/// </summary>
public static class HomeEndpoints
{
    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(60);

    public static void MapHomeEndpoints(this RouteGroupBuilder api) => api.MapGet("/home", Get).WithTags("Home");

    private static async Task<HomeResponse> Get(string? mode, ModeSyncDbContext db, CurrentUser me, WeatherService weather, TimeProvider time, CancellationToken ct)
    {
        var view = LocationAccess.Code<HomeView>(mode, "mode") ?? HomeView.Active;
        var now = time.GetUtcNow();
        var user = await db.Users.AsNoTracking().Where(u => u.Id == me.UserId)
            .Select(u => new { u.ActiveLocationId, u.FavoriteCurrencies, u.FxSource, u.HomeLayout }).SingleAsync(ct);
        var members = await db.LocationMembers.AsNoTracking().Include(m => m.Location)
            .Where(m => m.UserId == me.UserId).OrderBy(m => m.SortOrder).ThenBy(m => m.JoinedAt).ToListAsync(ct);
        var active = members.FirstOrDefault(m => m.LocationId == user.ActiveLocationId) ?? members.FirstOrDefault();

        var power = await PowerAsync(db, members.Select(m => m.Location).ToList(), now, ct);
        var tasks = (await TaskEndpoints.Today(db, me, time, ct))
            .Where(t => t.Assignees.Count == 0 || t.Assignees.Any(a => a.UserId == me.UserId)).ToList();

        // P0: тривога й аварійні відключення у відстежуваних (не приглушених) локаціях; активна — першою.
        var safety = new List<HomeItem>();
        foreach (var m in members.Where(m => m.HomeMode == HomeMode.Followed))
        {
            var first = m == active ? 0 : 1;
            if (m.Location.CurrentAlertState == AlertState.AirAlert)
            {
                safety.Add(new("AIR_ALERT", m.LocationId, "P0", "air_alert_in_location", Key(first, m.Location.AlertStateChangedAt), m.Location.Name, m.Location.AlertStateChangedAt));
            }
            else if (m.Location.CurrentAlertState == AlertState.YellowAlert)
            {
                safety.Add(new("AIR_ALERT", m.LocationId, "P0", "yellow_alert_in_location", Key(first, m.Location.AlertStateChangedAt), m.Location.Name, m.Location.AlertStateChangedAt));
            }

            if (power[m.LocationId].Today?.Status == PowerSchedule.EmergencyShutdowns)
            {
                safety.Add(new("EMERGENCY_SHUTDOWN", m.LocationId, "P0", "emergency_shutdowns_in_region", Key(first, null) + 1, m.Location.Name));
            }
        }

        // P1: відключення в активній локації протягом години й справи з часом у найближчу годину.
        var nowItems = new List<HomeItem>();
        if (active is not null && power[active.LocationId] is { NextAt: { } at, NextState: PowerState.Off } && at - now <= Soon)
        {
            nowItems.Add(new("POWER_OFF_SOON", active.LocationId, "P1", "power_off_within_hour", Key(0, at), null, at));
        }

        var activeTasks = tasks.Where(t => t.LocationId == active?.LocationId).ToList();
        foreach (var t in activeTasks.Where(t => t is { DueHasTime: true, IsOverdue: false, DueAt: { } due } && due - now <= Soon))
        {
            nowItems.Add(new("TASK_DUE_SOON", t.LocationId, "P1", "task_due_within_hour", Key(1, t.DueAt), t.Title, t.DueAt));
        }

        // P2: мої справи активної локації; без світла справи, що його потребують, — у «Недоступні зараз»;
        // під час тривоги дозволені й екстрені — вище.
        var noPower = active?.Location.CurrentPowerState == PowerState.Off;
        var alert = active?.Location.CurrentAlertState == AlertState.AirAlert;
        var mine = activeTasks.Select(t =>
        {
            var available = !(noPower && t.RequiresPower) && !(alert && !t.AllowedDuringAlert && !t.IsEmergencyAction);
            var group = alert && t.IsEmergencyAction ? 0 : t.IsOverdue ? 1 : noPower && !t.RequiresPower ? 2 : 3;
            return new HomeTask(t, "P2", !available ? (noPower && t.RequiresPower ? "requires_power" : "not_during_alert") : t.IsOverdue ? "overdue" : "due_today", Key(group, t.DueAt), available);
        }).OrderBy(t => t.SortKey).ToList();

        var unseen = await WhatsNewEndpoints.UnseenAsync(db, me.UserId!.Value, now, ct);
        var uids = members.Select(m => AirAlertRules.Uid(m.Location.RegionId)).OfType<int>().Distinct().ToList();
        var seenRegions = uids.Count == 0 ? [] : (await db.AirAlertRegions.Where(r => uids.Contains(r.Uid)).Select(r => r.Uid).ToListAsync(ct)).ToHashSet();
        var cards = members.Select(m => Card(m, m == active, power[m.LocationId], tasks, unseen.GetValueOrDefault(m.LocationId), seenRegions, now)).ToList();
        var ordered = cards.OrderBy(c => c.SortKey).ToList();

        var weatherResult = active?.Location is { GeoLat: { } lat, GeoLng: { } lng } ? await weather.CachedAsync(lat, lng, ct) : null;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var currencies = user.FavoriteCurrencies;
        var rates = (await db.ExchangeRates.AsNoTracking()
                .Where(r => currencies.Contains(r.Currency) && r.Source == user.FxSource && r.RateDate <= today.AddDays(1) && r.RateDate > today.AddDays(-10))
                .ToListAsync(ct))
            .GroupBy(r => r.Currency).Select(g => g.MaxBy(r => r.RateDate)!)
            .OrderBy(r => currencies.IndexOf(r.Currency))
            .Select(r => new HomeRate(r.Currency, r.Source, r.RateDate, r.RateOfficial, r.RateBuy, r.RateSell, r.RateCross)).ToList();

        var followed = members.Where(m => m.HomeMode == HomeMode.Followed).ToList();
        var attention = await HomeAttention.AttentionAsync(db, me, [.. followed.Select(m => m.LocationId)], time, ct);
        var timeline = await HomeAttention.TimelineAsync(
            db, me, tasks.Where(t => followed.Any(m => m.LocationId == t.LocationId)), followed.Select(m => (m.Location, power[m.LocationId].Today)), time, ct);

        return new HomeResponse(
            view,
            active?.LocationId,
            safety.Count + nowItems.Count + mine.Count(t => t.Available) + attention.Count,
            [.. safety.OrderBy(s => s.SortKey)],
            active is null ? null : cards.Single(c => c.IsActive),
            [.. nowItems.OrderBy(i => i.SortKey)],
            [.. mine.Where(t => t.Available)],
            [.. mine.Where(t => !t.Available)],
            view == HomeView.Active ? [.. ordered.Where(c => !c.IsActive && c.HomeMode == HomeMode.Followed).Select(c => c with { PriorityClass = Max(c.PriorityClass, "P3") })] : [],
            view == HomeView.All ? ordered : [],
            attention,
            weatherResult is null ? null : WeatherEndpoints.From(weatherResult),
            active?.Location.GeoLat is null ? DataStatus.NotConfigured : weatherResult is null ? DataStatus.Loading : DataStatus.Ready,
            rates,
            active is null ? null : new HomeTomorrowPower(active.LocationId, power[active.LocationId].Tomorrow?.Status, power[active.LocationId].Tomorrow?.Intervals ?? []),
            timeline,
            user.HomeLayout.Count > 0 ? user.HomeLayout : UserSettings.HomeBlocks);
    }

    /// <summary>Картки: активна → з P0/P1 → закріплені в порядку користувача → решта.</summary>
    private static HomeLocationCard Card(
        LocationMember m, bool isActive, LocationPower power, List<TaskResponse> tasks, int whatsNew, HashSet<int> seenRegions, DateTimeOffset now)
    {
        var l = m.Location;
        var own = tasks.Where(t => t.LocationId == l.Id).ToList();
        var critical = m.HomeMode == HomeMode.Followed
            && (AirAlertRules.IsActive(l.CurrentAlertState) || power.Today?.Status == PowerSchedule.EmergencyShutdowns);
        var soon = power is { NextAt: { } at, NextState: PowerState.Off } && at - now <= Soon;
        var priority = critical ? "P0" : soon ? "P1" : isActive ? "P2" : "P3";
        var group = isActive ? 0 : critical || soon ? 1 : m.IsPinned ? 2 : 3;
        return new HomeLocationCard(
            l.Id, l.Name, m.Color, m.Icon, isActive, m.HomeMode, m.IsPinned, l.CurrentPowerState, power.NextAt, power.NextState, l.CurrentAlertState,
            own.Count, own.Count(t => t.IsOverdue), whatsNew, priority, group * 1_000_000L + m.SortOrder,
            l.PowerSourceId is null ? DataStatus.NotConfigured : l.PowerScheduleUnavailable ? DataStatus.Unavailable : power.Today is null ? DataStatus.Loading : DataStatus.Ready,
            AirAlertRules.Uid(l.RegionId) is not { } uid ? DataStatus.NotConfigured : seenRegions.Contains(uid) ? DataStatus.Ready : DataStatus.Loading);
    }

    private sealed record LocationPower(PowerScheduleDay? Today, PowerScheduleDay? Tomorrow, DateTimeOffset? NextAt, PowerState? NextState);

    /// <summary>Графік на сьогодні й завтра і наступна зміна стану світла за ним (хвилина за хвилиною, до кінця завтра).</summary>
    private static async Task<Dictionary<Guid, LocationPower>> PowerAsync(ModeSyncDbContext db, List<Location> locations, DateTimeOffset now, CancellationToken ct)
    {
        var sources = locations.Where(l => l.PowerSourceId is not null).Select(l => l.PowerSourceId!.Value).Distinct().ToList();
        var from = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-1);
        var days = sources.Count == 0 ? []
            : await db.PowerScheduleDays.AsNoTracking().Where(d => sources.Contains(d.PowerSourceId) && d.Date >= from && d.Date <= from.AddDays(3)).ToListAsync(ct);
        var result = new Dictionary<Guid, LocationPower>();
        foreach (var l in locations)
        {
            var zone = LocalTime.Zone(l.TimeZone);
            var today = LocalTime.Today(now, zone);
            var todayDay = PowerScheduleSync.DayFor(l, days.Where(d => d.Date == today));
            var tomorrowDay = PowerScheduleSync.DayFor(l, days.Where(d => d.Date == today.AddDays(1)));
            var local = TimeZoneInfo.ConvertTime(now, zone);
            var start = local.Hour * 60 + local.Minute;
            var (nextAt, nextState) = ((DateTimeOffset?)null, (PowerState?)null);
            if (PowerSchedule.NextChange(todayDay, tomorrowDay, l.CurrentPowerState, start) is var (minute, state))
            {
                nextAt = LocalTime.ToUtc(today.AddDays(minute / 1440), TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute % 1440)), zone);
                nextState = state;
            }

            result[l.Id] = new(todayDay, tomorrowDay, nextAt, nextState);
        }

        return result;
    }

    private static long Key(int group, DateTimeOffset? at) => group * 10_000_000_000_000L + (at?.ToUnixTimeSeconds() ?? 9_999_999_999L);

    private static string Max(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a : b;
}
