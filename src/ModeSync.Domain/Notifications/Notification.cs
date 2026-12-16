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

public enum DevicePlatform
{
    Ios,
    Android,
    Web,
}

/// <summary>Токен FCM пристрою (сесії), зі звуком і вібрацією саме цього пристрою.</summary>
public class DeviceToken
{
    public const int TokenMaxLength = 4096;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public Guid SessionId { get; set; }

    public DevicePlatform Platform { get; set; }

    public required string Token { get; set; }

    /// <summary>Звук тривоги: <c>loud</c> — гучний з обходом «Не турбувати» (за дозволом пристрою), <c>system</c> — системний.</summary>
    public string Sound { get; set; } = "system";

    public bool Vibrate { get; set; } = true;

    public DateTimeOffset LastSeenAt { get; set; }
}
