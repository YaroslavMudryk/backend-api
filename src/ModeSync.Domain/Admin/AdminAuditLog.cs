namespace ModeSync.Domain.Admin;

/// <summary>Дія адміністратора: хто, що, над чим, що було → що стало, чому. Записи лише додаються.</summary>
public class AdminAuditLog
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid AdminId { get; set; }

    /// <summary>Наприклад <c>integration.disable</c>, <c>job.trigger</c>.</summary>
    public required string Action { get; set; }

    public Guid? TargetUserId { get; set; }

    /// <summary>Ключ інтеграції, задачі тощо.</summary>
    public string? TargetRef { get; set; }

    /// <summary>JSON стану до зміни.</summary>
    public string? Before { get; set; }

    /// <summary>JSON стану після зміни.</summary>
    public string? After { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
