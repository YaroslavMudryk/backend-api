using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModeSync.Domain.Alerts;
using ModeSync.Domain.History;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Integrations;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Alerts;

public sealed class AlertsInUaOptions
{
    public string BaseUrl { get; set; } = "https://api.alerts.in.ua/";

    /// <summary>Лише на сервері: правила сервісу забороняють віддавати токен у клієнти.</summary>
    public string? Token { get; set; }

    /// <summary>Скільки запитів робить один запуск задачі (раз на хвилину).</summary>
    public int PollsPerRun { get; set; } = 6;

    public int PollIntervalSeconds { get; set; } = 10;

    /// <summary>Наша межа на хвилину; жорсткий ліміт джерела — 12.</summary>
    public int PerMinuteCap { get; set; } = 10;

    /// <summary>Скільки без успішної відповіді дані вважаються застарілими.</summary>
    public int StaleAfterSeconds { get; set; } = 60;
}

public sealed record AirAlertPoll(bool Requested, bool Changed, int LocationsUpdated, int Events, string? Error);

/// <summary>
/// Один запит статусів усіх регіонів з <c>If-Modified-Since</c>; зміна відразу оновлює стан локацій,
/// а події для сповіщень проходять через <see cref="AirAlertRules.Step"/>.
/// </summary>
public sealed class AirAlertSync(HttpClient http, IOptions<AlertsInUaOptions> options, IntegrationMeter meter, ModeSyncDbContext db, TimeProvider time)
{
    public const string Path = "v2/iot/active_air_raid_alerts.json";

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.Token);

    public async Task<AirAlertPoll> PollAsync(CancellationToken ct)
    {
        var o = options.Value;
        var now = time.GetUtcNow();
        var state = await meter.StateAsync(Integration.AirAlerts, "alerts.in.ua", ct);
        var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        if (state.PausedUntil > now || !await meter.TryCountAsync(Integration.AirAlerts, UsageGranularity.Minute, minute, o.PerMinuteCap, ct))
        {
            return new(false, false, 0, await SettleAsync(null, now, ct), null);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(o.BaseUrl), Path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.Token);
        // Новий регіон, якого ще немає в таблиці, потребує повного рядка статусів, а не «не змінилось».
        var known = await db.AirAlertRegions.Select(r => r.Uid).ToListAsync(ct);
        var unknownRegion = (await WatchedAsync(ct)).Except(known).Any();
        if (!unknownRegion && DateTimeOffset.TryParse(state.Marker, CultureInfo.InvariantCulture, out var since))
        {
            request.Headers.IfModifiedSince = since;
        }

        string? statuses = null;
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var until = now + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
                await meter.FailedAsync(Integration.AirAlerts, UsageGranularity.Minute, minute, now, "429 Too Many Requests", rateLimited: true, until, ct);
                return new(true, false, 0, 0, "429");
            }

            if (response.StatusCode != HttpStatusCode.NotModified)
            {
                response.EnsureSuccessStatusCode();
                statuses = (await response.Content.ReadAsStringAsync(ct)).Trim().Trim('"');
                var modified = response.Content.Headers.LastModified?.ToString("R");
                await db.Integrations.Where(i => i.Key == Integration.AirAlerts).ExecuteUpdateAsync(s => s.SetProperty(i => i.Marker, modified), ct);
            }
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            await meter.FailedAsync(Integration.AirAlerts, UsageGranularity.Minute, minute, now, e.Message, rateLimited: false, null, ct);
            return new(true, false, 0, 0, e.Message);
        }

        await meter.SucceededAsync(Integration.AirAlerts, now, ct: ct);
        var events = await SettleAsync(statuses, now, ct);
        var regions = await db.AirAlertRegions.AsNoTracking().ToDictionaryAsync(r => r.Uid, r => r.State, ct);
        var locations = await ApplyAsync(uid => statuses is null ? regions.TryGetValue(uid, out var known) ? known : null : AirAlertRules.StateAt(statuses, uid), now, ct);
        return new(true, statuses is not null, locations, events, null);
    }

    /// <summary>Дані застаріли, якщо успішної відповіді не було довше за <see cref="AlertsInUaOptions.StaleAfterSeconds"/>.</summary>
    public async Task<(bool Stale, DateTimeOffset? LastSuccessAt)> FreshnessAsync(CancellationToken ct)
    {
        var last = await db.Integrations.Where(i => i.Key == Integration.AirAlerts).Select(i => i.LastSuccessAt).FirstOrDefaultAsync(ct);
        return (last is null || time.GetUtcNow() - last > TimeSpan.FromSeconds(options.Value.StaleAfterSeconds), last);
    }

    /// <summary>Історія тривог: закрити відкритий період регіону й відкрити новий, якщо тривога (червона чи жовта) триває.</summary>
    private async Task RecordAsync(int uid, AlertState state, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var open in await db.AirAlertPeriods.Where(p => p.RegionUid == uid && p.EndedAt == null).ToListAsync(ct))
        {
            open.EndedAt = now;
        }

        if (AirAlertRules.IsActive(state))
        {
            db.AirAlertPeriods.Add(new AirAlertPeriod { RegionUid = uid, Level = state, StartedAt = now });
        }
    }

    private async Task<HashSet<int>> WatchedAsync(CancellationToken ct) =>
        (await db.Locations.Where(l => l.RegionId != null).Select(l => l.RegionId).Distinct().ToListAsync(ct))
            .Select(AirAlertRules.Uid).OfType<int>().ToHashSet();

    /// <summary>Новий стан одразу в локаціях регіону (зокрема щойно прив'язаних до нього).</summary>
    private async Task<int> ApplyAsync(Func<int, AlertState?> stateOf, DateTimeOffset now, CancellationToken ct)
    {
        var updated = 0;
        var ended = new List<Guid>();
        foreach (var location in await db.Locations.Where(l => l.RegionId != null).ToListAsync(ct))
        {
            if (AirAlertRules.Uid(location.RegionId) is { } uid && stateOf(uid) is { } observed && observed != location.CurrentAlertState)
            {
                if (AirAlertRules.IsActive(location.CurrentAlertState) && !AirAlertRules.IsActive(observed))
                {
                    ended.Add(location.Id);
                }

                (location.CurrentAlertState, location.AlertStateChangedAt) = (observed, now);
                updated++;
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var id in ended)
        {
            await Reminders.ConditionReminders.TriggerAsync(db, Reminders.ConditionReminders.AlertEnded, id, now, ct);
        }

        return updated;
    }

    /// <summary>
    /// Події регіонів, за якими стежать локації. Новий регіон приймає поточний стан мовчки — після запуску чи простою
    /// сервера сповіщаємо лише про подальші зміни. Без нових даних (304) дозріває лише відкладений відбій.
    /// </summary>
    private async Task<int> SettleAsync(string? statuses, DateTimeOffset now, CancellationToken ct)
    {
        // Опитування з задачі й «Перевірити зараз» в адмінці можуть збігтися: по одному, щоб не продублювати регіон і подію.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('air_alert_settle'))", ct);
        var watched = await WatchedAsync(ct);
        var regions = await db.AirAlertRegions.Where(r => watched.Contains(r.Uid)).ToDictionaryAsync(r => r.Uid, ct);
        var events = 0;
        var fired = new List<(int Uid, AlertState Kind)>();
        foreach (var uid in watched)
        {
            var observed = statuses is null ? regions.GetValueOrDefault(uid)?.State : AirAlertRules.StateAt(statuses, uid);
            if (observed is not { } seen)
            {
                continue;
            }

            if (!regions.TryGetValue(uid, out var region))
            {
                db.AirAlertRegions.Add(new AirAlertRegion { Uid = uid, State = seen, NotifiedState = seen, ChangedAt = now });
                await RecordAsync(uid, seen, now, ct);
                continue;
            }

            var before = region.State;
            var step = AirAlertRules.Step(region, seen, now);
            if (region.State != before)
            {
                await RecordAsync(uid, region.State, now, ct);
            }

            if (step is { } kind)
            {
                db.AirAlertEvents.Add(new AirAlertEvent { RegionUid = uid, Kind = kind, CreatedAt = now });
                fired.Add((uid, kind));
                events++;
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await NotifyAsync(fired, now, ct);
        return events;
    }

    /// <summary>Учасникам локацій регіонів — одне сповіщення на людину зі списком її локацій.</summary>
    private async Task NotifyAsync(List<(int Uid, AlertState Kind)> fired, DateTimeOffset now, CancellationToken ct)
    {
        if (fired.Count == 0)
        {
            return;
        }

        var locations = await db.Locations.Where(l => l.RegionId != null).Select(l => new { l.Id, l.RegionId }).ToListAsync(ct);
        foreach (var group in fired.GroupBy(f => f.Kind))
        {
            var uids = group.Select(f => f.Uid).ToHashSet();
            var ids = locations.Where(l => AirAlertRules.Uid(l.RegionId) is { } u && uids.Contains(u)).Select(l => l.Id).ToList();
            var recipients = await db.LocationMembers.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter])
                .Where(m => ids.Contains(m.LocationId)).Select(m => new Recipient(m.UserId, m.LocationId)).ToListAsync(ct);
            var (type, title) = group.Key switch
            {
                AlertState.AirAlert => (NotificationCatalog.AlertStarted, "@notify.alert_started"),
                AlertState.YellowAlert => (NotificationCatalog.AlertStarted, "@notify.alert_yellow"),
                _ => (NotificationCatalog.AlertEnded, "@notify.alert_ended"),
            };
            await Notifier.PublishAsync(db, new NotificationDraft(type, title, DedupKey: $"{type}:{group.Key}:{string.Join(',', uids.Order())}", ListLocations: true), recipients, now, ct);
        }
    }
}
