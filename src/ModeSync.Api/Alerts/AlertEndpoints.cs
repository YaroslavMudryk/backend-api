using ModeSync.Infrastructure.Alerts;

namespace ModeSync.Api.Alerts;

public sealed record AlertRegionResponse(int Uid, string Name);

public sealed record AlertStatusResponse(bool Stale, DateTimeOffset? LastSuccessAt, string Disclaimer);

/// <summary>Довідник регіонів тривог і свіжість даних. Стан тривоги кожної локації — у її картці.</summary>
public static class AlertEndpoints
{
    /// <summary>UID областей і міст з особливим статусом з документації alerts.in.ua.</summary>
    public static readonly IReadOnlyList<AlertRegionResponse> Oblasts =
    [
        new(29, "Автономна Республіка Крим"), new(4, "Вінницька область"), new(8, "Волинська область"), new(9, "Дніпропетровська область"),
        new(28, "Донецька область"), new(10, "Житомирська область"), new(11, "Закарпатська область"), new(12, "Запорізька область"),
        new(13, "Івано-Франківська область"), new(14, "Київська область"), new(15, "Кіровоградська область"), new(16, "Луганська область"),
        new(27, "Львівська область"), new(17, "Миколаївська область"), new(18, "Одеська область"), new(19, "Полтавська область"),
        new(5, "Рівненська область"), new(20, "Сумська область"), new(21, "Тернопільська область"), new(22, "Харківська область"),
        new(23, "Херсонська область"), new(3, "Хмельницька область"), new(24, "Черкаська область"), new(26, "Чернівецька область"),
        new(25, "Чернігівська область"), new(31, "м. Київ"), new(30, "м. Севастополь"),
    ];

    public static void MapAlertEndpoints(this RouteGroupBuilder api)
    {
        var alerts = api.MapGroup("/alerts").WithTags("Alerts");
        alerts.MapGet("/regions", () => Oblasts);
        alerts.MapGet("/status", Status);
    }

    private static async Task<AlertStatusResponse> Status(AirAlertSync sync, CancellationToken ct)
    {
        var (stale, last) = await sync.FreshnessAsync(ct);
        return new(stale, last, "ModeSync does not replace official air raid alerts");
    }
}
