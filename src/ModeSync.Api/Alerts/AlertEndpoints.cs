using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using ModeSync.Api.Locations;
using ModeSync.Infrastructure.Alerts;

namespace ModeSync.Api.Alerts;

public enum AlertRegionKind
{
    Oblast,
    City,
    Raion,
    Hromada,
}

/// <param name="Path">Назва з батьківськими рівнями: «Луцька громада, Луцький район, Волинська область».</param>
public sealed record AlertRegionResponse(int Uid, string Name, AlertRegionKind Kind, int? ParentUid, string Path);

public sealed record AlertStatusResponse(bool Stale, DateTimeOffset? LastSuccessAt, string Disclaimer);

/// <summary>Довідник регіонів тривог і свіжість даних. Стан тривоги кожної локації — у її картці.</summary>
public static class AlertEndpoints
{
    private sealed record Row(int Uid, string Name, AlertRegionKind Kind, int? ParentUid);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };

    /// <summary>
    /// Усі UID alerts.in.ua: області, міста з особливим статусом, райони й громади (1622 записи) з таблиці
    /// «Повний список локацій» у документації devs.alerts.in.ua. Батько громади — район, району — область.
    /// </summary>
    public static readonly IReadOnlyList<AlertRegionResponse> All = Load();

    public static IReadOnlyList<AlertRegionResponse> Oblasts => [.. All.Where(r => r.ParentUid is null)];

    private static List<AlertRegionResponse> Load()
    {
        using var stream = typeof(AlertEndpoints).Assembly.GetManifestResourceStream("alert-regions.json")!;
        var rows = JsonSerializer.Deserialize<List<Row>>(stream, Json)!;
        var byUid = rows.ToDictionary(r => r.Uid);
        string PathOf(Row r) => r.ParentUid is { } p && byUid.TryGetValue(p, out var parent) ? $"{r.Name}, {PathOf(parent)}" : r.Name;
        return [.. rows.Select(r => new AlertRegionResponse(r.Uid, r.Name, r.Kind, r.ParentUid, PathOf(r)))];
    }

    /// <summary>Без параметрів — області; <c>parent_uid</c> — райони області чи громади району; <c>q</c> (від 2 символів) — пошук на всіх рівнях; <c>uid</c> — один запис.</summary>
    private static IEnumerable<AlertRegionResponse> Regions(
        [FromQuery(Name = "parent_uid")] int? parentUid, string? q, int? uid)
    {
        if (uid is { } id)
        {
            return All.Where(r => r.Uid == id);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            return term.Length < 2
                ? throw LocationAccess.Invalid("q", "too_short")
                : All.Where(r => r.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)).OrderBy(r => r.Kind).ThenBy(r => r.Name, StringComparer.CurrentCulture).Take(30);
        }

        return All.Where(r => r.ParentUid == parentUid).OrderBy(r => r.Name, StringComparer.CurrentCulture);
    }

    public static void MapAlertEndpoints(this RouteGroupBuilder api)
    {
        var alerts = api.MapGroup("/alerts").WithTags("Alerts");
        alerts.MapGet("/regions", Regions);
        alerts.MapGet("/status", Status);
    }

    private static async Task<AlertStatusResponse> Status(AirAlertSync sync, CancellationToken ct)
    {
        var (stale, last) = await sync.FreshnessAsync(ct);
        return new(stale, last, "ModeSync does not replace official air raid alerts");
    }
}
