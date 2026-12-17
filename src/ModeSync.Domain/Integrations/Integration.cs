namespace ModeSync.Domain.Integrations;

public enum IntegrationStatus
{
    Ok,
    Degraded,
    Failing,
    Disabled,
}

public enum UsageGranularity
{
    Minute,
    Hour,
    Day,
}

/// <summary>Зовнішня інтеграція: стан, квота з заголовків джерела й пауза після <c>429</c>.</summary>
public class Integration
{
    public const string AlertsEnergy = "alerts-energy";

    public const string AirAlerts = "air-alerts";

    public const string Nbu = "nbu";

    public const string Privat = "privat";

    public const string Mono = "mono";

    public const string OpenMeteo = "open-meteo";

    public required string Key { get; set; }

    public required string Name { get; set; }

    public IntegrationStatus Status { get; set; }

    public DateTimeOffset? LastSuccessAt { get; set; }

    public DateTimeOffset? LastFailureAt { get; set; }

    public string? LastError { get; set; }

    public int ConsecutiveFailures { get; set; }

    public int? QuotaRemaining { get; set; }

    public DateTimeOffset? QuotaResetsAt { get; set; }

    /// <summary>Не надсилати запитів до цього часу (<c>daily_limit</c> чи <c>Retry-After</c>).</summary>
    public DateTimeOffset? PausedUntil { get; set; }

    /// <summary>Мінімальний інтервал між запитами (Монобанк — 5 хв).</summary>
    public int? MinIntervalSeconds { get; set; }

    public DateTimeOffset? LastRequestAt { get; set; }

    /// <summary>Інтервал між запитами, заданий адміном; запити частіше пропускаються.</summary>
    public int? AdminIntervalSeconds { get; set; }

    /// <summary>Ліміт запитів у вікні <see cref="UsageGranularity"/> (з останнього підрахунку) — для «використано N %».</summary>
    public int? UsageLimit { get; set; }

    public UsageGranularity? UsageGranularity { get; set; }

    /// <summary>Коли адмінам востаннє повідомили про збій (не частіше разу на <see cref="IntegrationHealth.AlertEvery"/>).</summary>
    public DateTimeOffset? AdminAlertedAt { get; set; }

    /// <summary>Останнє, що бачили в джерелі, щоб помітити зміну (для alerts.energy — <c>last-updated</c>).</summary>
    public string? Marker { get; set; }
}

/// <summary>Статус за помилками поспіль: 3 — <c>DEGRADED</c>, 10 — <c>FAILING</c>; успіх повертає <c>OK</c>. Вимкнена лишається вимкненою.</summary>
public static class IntegrationHealth
{
    public const int DegradedAfter = 3;

    public const int FailingAfter = 10;

    public static readonly TimeSpan AlertEvery = TimeSpan.FromMinutes(30);

    /// <summary>Повідомити адмінів: стан погіршився, і про цю проблему не повідомляли останні 30 хв.</summary>
    public static bool ShouldAlertAdmins(IntegrationStatus before, IntegrationStatus after, DateTimeOffset? alertedAt, DateTimeOffset now) =>
        after > before && after is IntegrationStatus.Degraded or IntegrationStatus.Failing && (alertedAt is null || now - alertedAt >= AlertEvery);

    public static IntegrationStatus AfterFailure(IntegrationStatus current, int consecutiveFailures) =>
        current == IntegrationStatus.Disabled ? current
        : consecutiveFailures >= FailingAfter ? IntegrationStatus.Failing
        : consecutiveFailures >= DegradedAfter ? IntegrationStatus.Degraded
        : current;

    public static IntegrationStatus AfterSuccess(IntegrationStatus current) =>
        current == IntegrationStatus.Disabled ? current : IntegrationStatus.Ok;
}

/// <summary>
/// Повідомлення адмінам про збій інтеграції. Доставку push і email читатиме модуль сповіщень;
/// користувачі бачать лише позначку «дані застаріли».
/// </summary>
public class IntegrationIncident
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string IntegrationKey { get; set; }

    public IntegrationStatus Status { get; set; }

    public string? Error { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DeliveredAt { get; set; }
}

/// <summary>Лічильники запитів за вікно; кожен запит рахується до відправлення, тож помилки й повтори теж.</summary>
public class IntegrationUsage
{
    public required string IntegrationKey { get; set; }

    public DateTimeOffset BucketStart { get; set; }

    public UsageGranularity Granularity { get; set; }

    public int Requests { get; set; }

    public int Errors { get; set; }

    public int RateLimited { get; set; }
}
