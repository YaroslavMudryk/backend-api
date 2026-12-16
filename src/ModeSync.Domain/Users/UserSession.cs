namespace ModeSync.Domain.Users;

public enum DeviceKind
{
    Phone,
    Tablet,
    Desktop,
}

public enum ClientApp
{
    Android,
    Ios,
    Web,
}

/// <summary>Вхід на пристрої («Мої пристрої»).</summary>
public class UserSession : Notifications.IDeviceNotificationProfile
{
    public const int CustomNameMaxLength = 40;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public DeviceKind DeviceKind { get; set; } = DeviceKind.Desktop;

    /// <summary>Бренд і модель телефона чи планшета («Samsung Galaxy S26 Ultra») або «Desktop».</summary>
    public string DeviceName { get; set; } = "Desktop";

    /// <summary>Назва від користувача; показується замість <see cref="DeviceName"/>.</summary>
    public string? CustomName { get; set; }

    public ClientApp Client { get; set; } = ClientApp.Web;

    public string? OsName { get; set; }

    public string? OsVersion { get; set; }

    /// <summary>Останній IP; стирається через 30 днів після <see cref="IpUpdatedAt"/>.</summary>
    public System.Net.IPAddress? Ip { get; set; }

    public DateTimeOffset? IpUpdatedAt { get; set; }

    public string? IpCountry { get; set; }

    public string? IpCity { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastActiveAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    /// <summary>Типи, які показує цей пристрій; <c>null</c> — усе, що ввімкнено в загальних налаштуваннях.</summary>
    public List<string>? NotifyTypes { get; set; }

    public Guid? NotifyPresetId { get; set; }

    public bool NotifyPresetModified { get; set; }

    /// <summary>Пауза лише цього пристрою.</summary>
    public DateTimeOffset? PauseUntil { get; set; }

    public bool PauseAllowAlerts { get; set; } = true;
}

/// <summary>
/// Refresh-токен сесії. Зберігається лише SHA-256 хеш. Кожне використання видає новий токен і позначає
/// цей використаним; повторне пред'явлення використаного означає крадіжку й відкликає всю сесію.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid SessionId { get; set; }

    public UserSession Session { get; set; } = null!;

    public required string TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }
}
