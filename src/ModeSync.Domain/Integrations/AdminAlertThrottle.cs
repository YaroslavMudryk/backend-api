namespace ModeSync.Domain.Integrations;

/// <summary>Коли адмінам востаннє повідомили про проблему з цим ключем (<c>usage:{інтеграція}</c>, <c>health:redis</c>, <c>job:{задача}</c>).</summary>
public class AdminAlertThrottle
{
    public required string Key { get; set; }

    public DateTimeOffset SentAt { get; set; }
}
