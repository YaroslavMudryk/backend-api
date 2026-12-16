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

public enum BannerLevel
{
    Info,
    Warning,
    Error,
    Success,
}

public enum BannerAudience
{
    All,
    Region,
    Admins,
    Web,
    Mobile,
}

/// <summary>Системний банер адміна: показується своїй аудиторії у своєму періоді.</summary>
public class SystemBanner
{
    public const int TextMaxLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public BannerLevel Level { get; set; }

    public required string TextUk { get; set; }

    public required string TextEn { get; set; }

    public string? LinkUrl { get; set; }

    public BannerAudience Audience { get; set; }

    /// <summary>Для <see cref="BannerAudience.Region"/>: регіон локації користувача.</summary>
    public string? RegionCode { get; set; }

    public DateTimeOffset StartsAt { get; set; }

    public DateTimeOffset EndsAt { get; set; }

    public bool Dismissible { get; set; } = true;

    /// <summary>Ще й системне сповіщення аудиторії в момент створення.</summary>
    public bool AlsoNotify { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class SystemBannerDismissal
{
    public Guid BannerId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset DismissedAt { get; set; }
}

