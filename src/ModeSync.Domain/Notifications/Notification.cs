namespace ModeSync.Domain.Notifications;

/// <summary>Запис у центрі сповіщень. Лежить тут завжди, незалежно від каналів доставки.</summary>
public class Notification
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    /// <summary>Тип з каталогу, наприклад <c>event.reminder</c>.</summary>
    public required string TypeKey { get; set; }

    public Guid? LocationId { get; set; }

    public required string Title { get; set; }

    public string? Body { get; set; }

    public string? TargetType { get; set; }

    public Guid? TargetId { get; set; }

    /// <summary>Однотипні з тим самим ключем об'єднуються в дайджесті.</summary>
    public string? GroupKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    /// <summary>Коли доставити (тихі години, дайджест); <c>null</c> — одразу.</summary>
    public DateTimeOffset? ScheduledFor { get; set; }
}
