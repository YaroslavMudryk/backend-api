namespace ModeSync.Domain.Users;

public enum ExportFormat
{
    Json,
    CsvZip,
}

public enum DataExportStatus
{
    Queued,
    Running,
    Ready,
    Expired,
    Failed,
}

/// <summary>Архів усіх даних користувача (ZIP). Готує <c>DataExportJob</c>; завантажити може лише власник 7 днів.</summary>
public class DataExport
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public ExportFormat Format { get; set; }

    public DataExportStatus Status { get; set; }

    /// <summary>
    /// Сам архів. ponytail: у PostgreSQL, бо об'єктного сховища немає; перенести в S3-сумісне сховище, коли архіви стануть великими.
    /// Після <see cref="ExpiresAt"/> стирається.
    /// </summary>
    public byte[]? Archive { get; set; }

    public long? SizeBytes { get; set; }

    public string? Error { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadyAt { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }
}
