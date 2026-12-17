using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Integrations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Admin;

public sealed record UsageWindow(UsageGranularity Granularity, DateTimeOffset BucketStart, int Requests, int Errors, int RateLimited);

public sealed record AdminIntegrationResponse(
    string Key,
    string Name,
    IntegrationStatus Status,
    int ConsecutiveFailures,
    DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt,
    string? LastError,
    int? QuotaRemaining,
    DateTimeOffset? QuotaResetsAt,
    DateTimeOffset? PausedUntil,
    int? MinIntervalSeconds,
    int? AdminIntervalSeconds,
    int? UsageLimit,
    UsageGranularity? UsageGranularity,
    IReadOnlyList<UsageWindow> Usage);

public sealed record AdminIncidentResponse(Guid Id, string IntegrationKey, IntegrationStatus Status, string? Error, DateTimeOffset CreatedAt);

/// <param name="MinIntervalSeconds">Не частіше за цей інтервал; 0 — прибрати обмеження адміна.</param>
public sealed record IntegrationEnabledRequest(bool? Enabled, int? MinIntervalSeconds = null);

/// <summary>Стан зовнішніх джерел: використання поточного вікна ліміту, помилки, збої для адмінів; вимкнення джерела.</summary>
public static class AdminIntegrations
{
    public static void MapAdminIntegrations(this RouteGroupBuilder admin)
    {
        var integrations = admin.MapGroup("/integrations").WithTags("Admin: integrations");
        integrations.MapGet("/", ListAsync);
        integrations.MapGet("/incidents", Incidents);
        integrations.MapPatch("/{key}", SetEnabled);
    }

    /// <summary>Для кожної інтеграції — останнє вікно кожної гранулярності (хвилина, година, доба).</summary>
    public static async Task<List<AdminIntegrationResponse>> ListAsync(ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-2);
        var usage = (await db.IntegrationUsages.AsNoTracking().Where(u => u.BucketStart >= since).ToListAsync(ct))
            .GroupBy(u => (u.IntegrationKey, u.Granularity))
            .Select(g => g.MaxBy(u => u.BucketStart)!)
            .ToLookup(u => u.IntegrationKey);
        return (await db.Integrations.AsNoTracking().OrderBy(i => i.Key).ToListAsync(ct)).Select(i => new AdminIntegrationResponse(
            i.Key, i.Name, i.Status, i.ConsecutiveFailures, i.LastSuccessAt, i.LastFailureAt, i.LastError, i.QuotaRemaining, i.QuotaResetsAt, i.PausedUntil, i.MinIntervalSeconds, i.AdminIntervalSeconds, i.UsageLimit, i.UsageGranularity,
            [.. usage[i.Key].OrderBy(u => u.Granularity).Select(u => new UsageWindow(u.Granularity, u.BucketStart, u.Requests, u.Errors, u.RateLimited))])).ToList();
    }

    private static Task<List<AdminIncidentResponse>> Incidents(ModeSyncDbContext db, CancellationToken ct) =>
        db.IntegrationIncidents.AsNoTracking().OrderByDescending(i => i.CreatedAt).Take(100)
            .Select(i => new AdminIncidentResponse(i.Id, i.IntegrationKey, i.Status, i.Error, i.CreatedAt)).ToListAsync(ct);

    /// <summary>
    /// Вимкнена інтеграція не робить запитів (<c>DISABLED</c>); увімкнення повертає <c>OK</c> з нуля помилок.
    /// Інтервал адміна (≥10 с) обмежує частоту запитів. Зміни — у журналі адміна.
    /// </summary>
    private static async Task<AdminIntegrationResponse> SetEnabled(
        string key, IntegrationEnabledRequest request, ModeSyncDbContext db, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var integration = await db.Integrations.SingleOrDefaultAsync(i => i.Key == key, ct) ?? throw new AppException(ErrorKind.NotFound, "integration_not_found");
        if (request.Enabled is null && request.MinIntervalSeconds is null)
        {
            throw LocationAccess.Invalid("enabled", "required");
        }

        var before = new { integration.Status, integration.AdminIntervalSeconds };
        if (request.Enabled is { } enabled)
        {
            (integration.Status, integration.ConsecutiveFailures) = (enabled ? IntegrationStatus.Ok : IntegrationStatus.Disabled, 0);
        }

        if (request.MinIntervalSeconds is { } seconds)
        {
            integration.AdminIntervalSeconds = seconds == 0 ? null : seconds is >= 10 and <= 86_400 ? seconds : throw LocationAccess.Invalid("min_interval_seconds", "range");
        }

        audit.Record("integration.update", before, new { integration.Status, integration.AdminIntervalSeconds }, targetRef: key);
        await db.SaveChangesAsync(ct);
        return (await ListAsync(db, time, ct)).Single(i => i.Key == key);
    }
}
