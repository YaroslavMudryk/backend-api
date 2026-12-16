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

    /// <summary>Останнє, що бачили в джерелі, щоб помітити зміну (для alerts.energy — <c>last-updated</c>).</summary>
    public string? Marker { get; set; }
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
