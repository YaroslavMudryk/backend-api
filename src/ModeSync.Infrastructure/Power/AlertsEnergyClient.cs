using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModeSync.Domain.Integrations;
using ModeSync.Domain.Power;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Power;

public sealed class AlertsEnergyOptions
{
    public string BaseUrl { get; set; } = "https://alerts.energy/api/v1/";

    /// <summary>Лише в секретах сервера; ніколи не потрапляє в логи й відповіді.</summary>
    public string? Token { get; set; }

    public int DailyLimit { get; set; } = 250;

    public int SetupReserve { get; set; } = 50;
}

public enum AeOutcome
{
    Ok,
    NotConfigured,
    OverBudget,
    Paused,
    RateLimited,
    Failed,
}

public sealed record AeResponse<T>(AeOutcome Outcome, T? Body = default, bool HasNext = false, string? Error = null);

public sealed record AeLastUpdated(string? Updated);

public sealed record AeInterval(int Start, int End, string? Kind);

public sealed record AePublished(List<AeInterval>? Intervals, int[]? Hours, int[]? Known, int[]? Possible, string? Status);

public sealed record AeShutdownRow(
    string? Initiator,
    string Queue,
    string? Updated,
    int[]? Today,
    int[]? Tomorrow,
    string? TodayDate,
    string? TomorrowDate,
    string? TodayStatus,
    string? TomorrowStatus,
    List<AeInterval>? TodayIntervals,
    List<AeInterval>? TomorrowIntervals,
    AePublished? TodayPublishedSchedule,
    AePublished? TomorrowPublishedSchedule);

public sealed record AeTerritory(string Katottg, string? ParentKatottg, string Name, string? FullName, string? Category, int Level);

public sealed record AeSettlementHit(AeTerritory Settlement, List<AeTerritory>? Ancestors);

/// <summary>
/// Клієнт alerts.energy API v1. Кожен запит (зокрема пошук і кожна сторінка) рахується в <c>integration_usage</c> до відправлення,
/// тож добовий бюджет не перевищують ні помилки, ні повтори. Після <c>429</c> інтеграція стає на паузу.
/// </summary>
public sealed partial class AlertsEnergyClient(HttpClient http, IOptions<AlertsEnergyOptions> options, ModeSyncDbContext db, TimeProvider time, ILogger<AlertsEnergyClient> logger)
{
    public const string Attribution = "Alerts Energy";

    public const string AttributionUrl = "https://alerts.energy";

    public static readonly TimeZoneInfo Kyiv = LocalTime.Zone("Europe/Kyiv");

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>Скільки запитів надіслав цей екземпляр (для метрик запуску задачі).</summary>
    public int Requests { get; private set; }

    public int RateLimited { get; private set; }

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.Token);

    public Task<AeResponse<AeLastUpdated>> LastUpdatedAsync(CancellationToken ct) =>
        GetAsync<AeLastUpdated>(PowerRequestKind.Check, "atu/shutdowns/last-updated", ct);

    public Task<AeResponse<List<AeShutdownRow>>> ShutdownsAsync(string katottg, int page, PowerRequestKind kind, CancellationToken ct) =>
        GetAsync<List<AeShutdownRow>>(kind, $"atu/{Uri.EscapeDataString(katottg)}/shutdowns?page={page}", ct);

    public Task<AeResponse<List<AeSettlementHit>>> SearchSettlementsAsync(string query, CancellationToken ct) =>
        GetAsync<List<AeSettlementHit>>(PowerRequestKind.Setup, $"atus/settlement-search?q={Uri.EscapeDataString(query)}", ct);

    /// <summary>Стан інтеграції; рядок створюється при першому зверненні.</summary>
    public async Task<Integration> StateAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO integrations (key, name, status, consecutive_failures) VALUES ({Integration.AlertsEnergy}, 'alerts.energy', 'Ok', 0) ON CONFLICT DO NOTHING", ct);
        return await db.Integrations.AsNoTracking().SingleAsync(i => i.Key == Integration.AlertsEnergy, ct);
    }

    /// <summary>Запитів за поточну київську добу.</summary>
    public async Task<int> UsedTodayAsync(CancellationToken ct)
    {
        var day = DayStart(time.GetUtcNow());
        return await db.IntegrationUsages
            .Where(u => u.IntegrationKey == Integration.AlertsEnergy && u.Granularity == UsageGranularity.Day && u.BucketStart == day)
            .Select(u => u.Requests).FirstOrDefaultAsync(ct);
    }

    public static DateTimeOffset DayStart(DateTimeOffset now) => LocalTime.ToUtc(LocalTime.Today(now, Kyiv), TimeOnly.MinValue, Kyiv);

    private async Task<AeResponse<T>> GetAsync<T>(PowerRequestKind kind, string path, CancellationToken ct)
    {
        var o = options.Value;
        if (!Configured)
        {
            return new(AeOutcome.NotConfigured);
        }

        var now = time.GetUtcNow();
        var state = await StateAsync(ct);
        if (state.PausedUntil > now)
        {
            return new(AeOutcome.Paused, Error: $"Paused until {state.PausedUntil:O}");
        }

        var remaining = state.QuotaResetsAt > now ? state.QuotaRemaining : null;
        if (!PowerBudgetPlanner.Allows(kind, remaining, o.SetupReserve) || !await CountAsync(now, PowerBudgetPlanner.Allowance(kind, o.DailyLimit, o.SetupReserve), ct))
        {
            return new(AeOutcome.OverBudget, Error: $"Daily budget for {kind} requests is spent");
        }

        Requests++;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(o.BaseUrl), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", o.Token);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            await FailAsync(now, e.Message, rateLimited: false, pausedUntil: null, ct);
            return new(AeOutcome.Failed, Error: e.Message);
        }

        using (response)
        {
            var quotaRemaining = Header(response, "X-RateLimit-Daily-Remaining");
            var resets = Header(response, "X-RateLimit-Daily-Reset") is { } unix ? DateTimeOffset.FromUnixTimeSeconds(unix) : (DateTimeOffset?)null;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                RateLimited++;
                var quota = await SafeReadAsync<AeQuotaExceeded>(response, ct);
                var retryAfter = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1);
                var until = quota?.Code == "daily_limit" && quota.ResetsAt is { } r ? r : now + retryAfter;
                RateLimitedLog(logger, quota?.Code, until);
                await FailAsync(now, $"429 {quota?.Code}", rateLimited: true, pausedUntil: until, ct);
                return new(AeOutcome.RateLimited, Error: $"429 {quota?.Code}, retry after {until:O}");
            }

            if (!response.IsSuccessStatusCode)
            {
                var error = $"HTTP {(int)response.StatusCode} for {path.Split('?')[0]}";
                await FailAsync(now, error, rateLimited: false, pausedUntil: null, ct);
                return new(AeOutcome.Failed, Error: error);
            }

            var body = await response.Content.ReadFromJsonAsync<T>(Json, ct);
            await db.Integrations.Where(i => i.Key == Integration.AlertsEnergy).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Status, IntegrationStatus.Ok)
                .SetProperty(i => i.LastSuccessAt, now)
                .SetProperty(i => i.ConsecutiveFailures, 0)
                .SetProperty(i => i.QuotaRemaining, i => quotaRemaining.HasValue ? (int?)quotaRemaining.Value : i.QuotaRemaining)
                .SetProperty(i => i.QuotaResetsAt, i => resets ?? i.QuotaResetsAt), ct);
            var hasNext = response.Headers.TryGetValues("X-Pagination-Has-Next", out var next) && next.FirstOrDefault() == "true";
            return new(AeOutcome.Ok, body, hasNext);
        }
    }

    /// <summary>Атомарно додає запит до добового лічильника, якщо не перевищено <paramref name="allowance"/>.</summary>
    private async Task<bool> CountAsync(DateTimeOffset now, int allowance, CancellationToken ct)
    {
        var day = DayStart(now);
        var counted = await db.Database.SqlQuery<int>($"""
            INSERT INTO integration_usage (integration_key, bucket_start, granularity, requests, errors, rate_limited)
            SELECT {Integration.AlertsEnergy}, {day}, 'Day', 1, 0, 0 WHERE {allowance} > 0
            ON CONFLICT (integration_key, bucket_start, granularity)
            DO UPDATE SET requests = integration_usage.requests + 1 WHERE integration_usage.requests < {allowance}
            RETURNING requests AS "Value"
            """).ToListAsync(ct);
        return counted.Count > 0;
    }

    private async Task FailAsync(DateTimeOffset now, string error, bool rateLimited, DateTimeOffset? pausedUntil, CancellationToken ct)
    {
        var day = DayStart(now);
        await db.IntegrationUsages
            .Where(u => u.IntegrationKey == Integration.AlertsEnergy && u.Granularity == UsageGranularity.Day && u.BucketStart == day)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Errors, u => u.Errors + 1).SetProperty(u => u.RateLimited, u => u.RateLimited + (rateLimited ? 1 : 0)), ct);
        await db.Integrations.Where(i => i.Key == Integration.AlertsEnergy).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.LastFailureAt, now)
            .SetProperty(i => i.LastError, error)
            .SetProperty(i => i.ConsecutiveFailures, i => i.ConsecutiveFailures + 1)
            .SetProperty(i => i.PausedUntil, i => pausedUntil ?? i.PausedUntil), ct);
    }

    private static int? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static async Task<TBody?> SafeReadAsync<TBody>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<TBody>(Json, ct);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    [LoggerMessage(LogLevel.Warning, "alerts.energy answered 429 ({AeCode}); paused until {AePausedUntil}")]
    private static partial void RateLimitedLog(ILogger logger, string? aeCode, DateTimeOffset aePausedUntil);

    private sealed record AeQuotaExceeded(string? Code, DateTimeOffset? ResetsAt);
}
