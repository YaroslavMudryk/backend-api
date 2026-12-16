namespace ModeSync.Domain.Calendar;

/// <summary>Підключення Google Calendar користувача: лише ModeSync → Google, лише записи після згоди.</summary>
public class GoogleCalendarConnection
{
    public const string Events = "EVENT";
    public const string Tasks = "TASK";

    public static readonly string[] AllTypes = [Events, Tasks];

    public Guid UserId { get; set; }

    /// <summary>Зашифровано (AES-GCM).</summary>
    public required string RefreshToken { get; set; }

    /// <summary>Зашифровано (AES-GCM).</summary>
    public string? AccessToken { get; set; }

    public DateTimeOffset? AccessTokenExpiresAt { get; set; }

    public string CalendarId { get; set; } = "primary";

    public List<string> Types { get; set; } = [.. AllTypes];

    /// <summary>Порожньо — усі локації; особисті події без локації синхронізуються завжди.</summary>
    public List<Guid> LocationIds { get; set; } = [];

    public bool Paused { get; set; }

    /// <summary>Записи, створені раніше, у Google не потрапляють.</summary>
    public DateTimeOffset ConnectedAt { get; set; }

    public DateTimeOffset? LastSyncedAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>Google відкликав доступ: потрібно підключити знову.</summary>
    public bool NeedsReconnect { get; set; }
}

/// <summary>Запис ModeSync ↔ подія в Google.</summary>
public class GoogleCalendarLink
{
    public Guid UserId { get; set; }

    /// <summary><see cref="GoogleCalendarConnection.Events"/> або <see cref="GoogleCalendarConnection.Tasks"/>.</summary>
    public required string SourceType { get; set; }

    public Guid SourceId { get; set; }

    public required string CalendarId { get; set; }

    public required string GoogleEventId { get; set; }

    /// <summary>Версія запису, вже надіслана в Google.</summary>
    public long SyncedVersion { get; set; }
}
