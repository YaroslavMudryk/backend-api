using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.History;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Power;

namespace ModeSync.Api.Power;

public sealed record PowerSourceRequest(
    string? Type = null,
    string? Name = null,
    JsonElement? Config = null,
    string? CheckUrl = null,
    int? SyncIntervalMinutes = null,
    bool? IsPublic = null);

public sealed record PowerSourceResponse(
    Guid Id,
    PowerSourceType Type,
    string Name,
    string? Katottg,
    JsonElement? Config,
    string? CheckUrl,
    int SyncIntervalMinutes,
    bool IsPublic,
    bool IsMine,
    PowerSourceStatus Status,
    DateTimeOffset? LastSuccessAt,
    string? LastError)
{
    public static PowerSourceResponse From(PowerSource s, Guid? me) => new(
        s.Id, s.Type, s.Name, s.Katottg, s.CreatedBy == me && s.Config is not null ? JsonElement.Parse(s.Config) : null, s.CheckUrl,
        s.SyncIntervalMinutes, s.IsPublic, s.CreatedBy == me, s.Status, s.LastSuccessAt, s.CreatedBy == me ? s.LastError : null);
}

public sealed record ManualStateRequest(PowerState? PowerState, DateTimeOffset? Until);

public sealed record ManualIntervalRequest(string? Start, string? End, OutageKind? Kind);

public sealed record ManualScheduleRequest(DateOnly? Date, IReadOnlyList<ManualIntervalRequest>? Intervals);

/// <summary>
/// Кастомні джерела графіків (сторінка громади, адаптер у коді, ручний графік), ручний стан світла
/// й ручне введення інтервалів. Налаштування парсера бачить і змінює лише автор; публічне джерело можуть обрати інші.
/// </summary>
public static class PowerSourceEndpoints
{
    public static void MapPowerSourceEndpoints(this RouteGroupBuilder api)
    {
        var sources = api.MapGroup("/power-sources").WithTags("Power");
        sources.MapGet("/", List);
        sources.MapPost("/", Create);
        sources.MapPatch("/{id:guid}", Update);
        sources.MapPost("/{id:guid}/test", Test).RequireRateLimiting("power_setup");

        var locations = api.MapGroup("/locations/{id:guid}").WithTags("Power");
        locations.MapPatch("/state", SetState);
        locations.MapPost("/power-schedule", SetManualSchedule);
    }

    private static async Task<List<PowerSourceResponse>> List(string? type, string? q, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var query = db.PowerSources.Where(s => s.Type == PowerSourceType.AlertsEnergy || s.IsPublic || s.CreatedBy == me.UserId);
        if (LocationAccess.Code<PowerSourceType>(type, "type") is { } t)
        {
            query = query.Where(s => s.Type == t);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = "%" + q.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(s => EF.Functions.ILike(s.Name, pattern));
        }

        return (await query.OrderBy(s => s.Name).Take(100).ToListAsync(ct)).Select(s => PowerSourceResponse.From(s, me.UserId)).ToList();
    }

    private static async Task<IResult> Create(PowerSourceRequest request, ModeSyncDbContext db, CurrentUser me, CustomSourceSync custom, CancellationToken ct)
    {
        var type = LocationAccess.Code<PowerSourceType>(request.Type, "type") ?? throw LocationAccess.Invalid("type", "required");
        if (type == PowerSourceType.AlertsEnergy)
        {
            throw LocationAccess.Invalid("type", "alerts_energy_sources_come_from_territory_search");
        }

        var source = new PowerSource { Type = type, Name = LocationAccess.Name(request.Name, 200), CreatedBy = me.UserId };
        Apply(source, request, custom);
        db.PowerSources.Add(source);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/power-sources/{source.Id}", PowerSourceResponse.From(source, me.UserId));
    }

    private static async Task<PowerSourceResponse> Update(Guid id, PowerSourceRequest request, ModeSyncDbContext db, CurrentUser me, CustomSourceSync custom, CancellationToken ct)
    {
        var source = await MineAsync(db, me, id, ct);
        if (request.Name is not null)
        {
            source.Name = LocationAccess.Name(request.Name, 200);
        }

        Apply(source, request, custom);
        if (request.Config is not null)
        {
            // Нові налаштування парсера — нова спроба з чистого аркуша.
            (source.Status, source.ConsecutiveFailures, source.LastSyncedAt) = (PowerSourceStatus.Ok, 0, null);
        }

        await db.SaveChangesAsync(ct);
        return PowerSourceResponse.From(source, me.UserId);
    }

    /// <summary>Пробний запуск парсера: що вдалося розпізнати, без збереження.</summary>
    private static async Task<IResult> Test(Guid id, ModeSyncDbContext db, CurrentUser me, CustomSourceSync custom, CancellationToken ct)
    {
        var source = await MineAsync(db, me, id, ct);
        if (source.Type is not (PowerSourceType.CustomPage or PowerSourceType.CustomAdapter))
        {
            throw LocationAccess.Invalid("type", "only_custom_page_or_adapter");
        }

        try
        {
            var queues = await custom.FetchAsync(source, ct);
            return Results.Ok(new { ok = true, queues = queues.Select(q => new { group = q.Group, intervals = q.Intervals }) });
        }
        catch (Exception e) when (e is HttpRequestException or FormatException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return Results.Ok(new { ok = false, error = e.Message });
        }
    }

    /// <summary>Ручний стан світла; діє до <c>until</c>, далі знову графік. Без графіка — поки не змінять.</summary>
    private static async Task<IResult> SetState(Guid id, ManualStateRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var location = (await LocationAccess.RequireAsync(db, me, id, LocationRole.Member, ct)).Location;
        var now = time.GetUtcNow();
        var state = request.PowerState ?? throw LocationAccess.Invalid("power_state", "required");
        if (request.Until is { } until && until <= now)
        {
            throw LocationAccess.Invalid("until", "must_be_in_future");
        }

        if (location.PowerSourceId is not null && !location.PowerScheduleUnavailable && request.Until is null)
        {
            throw LocationAccess.Invalid("until", "required_with_schedule");
        }

        var previous = location.CurrentPowerState;
        location.CurrentPowerState = state;
        location.PowerStateChangedAt = now;
        location.PowerStateManualUntil = request.Until;
        if (previous != state)
        {
            await PowerHistory.RecordAsync(db, location, PowerChangeSource.Manual, now, ct);
        }

        await db.SaveChangesAsync(ct);
        await PowerNotifications.StateAsync(db, location, previous, me.UserId, now, ct);
        return Results.Ok(new { power_state = location.CurrentPowerState, power_state_manual_until = location.PowerStateManualUntil });
    }

    /// <summary>Інтервали на день для локації з ручним графіком (замінюють уведені раніше на цей день).</summary>
    private static async Task<IResult> SetManualSchedule(
        Guid id, ManualScheduleRequest request, ModeSyncDbContext db, CurrentUser me, PowerScheduleSync store, TimeProvider time, CancellationToken ct)
    {
        var location = (await LocationAccess.RequireAsync(db, me, id, LocationRole.Member, ct)).Location;
        var source = location.PowerSourceId is { } sourceId ? await db.PowerSources.SingleOrDefaultAsync(s => s.Id == sourceId, ct) : null;
        if (source?.Type != PowerSourceType.ManualSchedule)
        {
            throw new AppException(ErrorKind.Conflict, "power_source_not_manual");
        }

        var now = time.GetUtcNow();
        var date = request.Date ?? LocalTime.Today(now, AlertsEnergyClient.Kyiv);
        var intervals = (request.Intervals ?? []).Select((i, n) =>
        {
            var parsed = CustomPageParser.ParseIntervals($"{i.Start}-{i.End}");
            return parsed.Count == 1 ? parsed[0] with { Kind = i.Kind ?? OutageKind.Definite } : throw LocationAccess.Invalid($"intervals[{n}]", "start_end_hh_mm");
        }).OrderBy(i => i.Start).ToList();
        await store.StoreAsync(source, [PowerScheduleSync.FullDay(source.Id, location.PowerGroup!, date, intervals, now)], now, ct);
        await db.SaveChangesAsync(ct);
        await store.TickAsync(ct);
        return Results.Ok(new { date, intervals });
    }

    private static async Task<PowerSource> MineAsync(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct)
    {
        var source = await db.PowerSources.SingleOrDefaultAsync(s => s.Id == id && (s.IsPublic || s.CreatedBy == me.UserId), ct)
            ?? throw new AppException(ErrorKind.NotFound, "power_source_not_found");
        return source.CreatedBy == me.UserId ? source : throw new AppException(ErrorKind.Forbidden, "power_source_author_only");
    }

    private static void Apply(PowerSource source, PowerSourceRequest request, CustomSourceSync custom)
    {
        if (request.Config is { } config)
        {
            Validate(source.Type, config, custom);
            source.Config = config.GetRawText();
        }
        else if (source.Config is null && source.Type is PowerSourceType.CustomPage or PowerSourceType.CustomAdapter)
        {
            throw LocationAccess.Invalid("config", "required");
        }

        if (request.CheckUrl is not null)
        {
            source.CheckUrl = request.CheckUrl.Length == 0 ? null : HttpUrl(request.CheckUrl, "check_url");
        }

        if (request.SyncIntervalMinutes is { } minutes)
        {
            source.SyncIntervalMinutes = minutes is >= CustomSourceSync.MinIntervalMinutes and <= 1440 ? minutes : throw LocationAccess.Invalid("sync_interval_minutes", "range:10..1440");
        }

        source.IsPublic = request.IsPublic ?? source.IsPublic;
    }

    private static void Validate(PowerSourceType type, JsonElement config, CustomSourceSync custom)
    {
        try
        {
            switch (type)
            {
                case PowerSourceType.CustomPage:
                    var page = config.Deserialize<PageConfig>(CustomPageParser.Json)!;
                    HttpUrl(page.Url, "config.url");
                    if (page.Format.Equals("HTML", StringComparison.OrdinalIgnoreCase) ? page.Selectors is null : !page.Format.Equals("JSON", StringComparison.OrdinalIgnoreCase))
                    {
                        throw LocationAccess.Invalid("config", "html_needs_selectors_or_format_json");
                    }

                    break;
                case PowerSourceType.CustomAdapter:
                    var adapter = config.Deserialize<AdapterConfig>(CustomPageParser.Json)!;
                    if (!custom.AdapterKeys.Contains(adapter.Adapter))
                    {
                        throw LocationAccess.Invalid("config.adapter", "unknown_adapter");
                    }

                    break;
            }
        }
        catch (Exception e) when (e is JsonException or NullReferenceException or ArgumentNullException)
        {
            throw LocationAccess.Invalid("config", "invalid_for_type");
        }
    }

    private static string HttpUrl(string? value, string field) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && value!.Length <= 500
            ? value
            : throw LocationAccess.Invalid(field, "http_url");
}
