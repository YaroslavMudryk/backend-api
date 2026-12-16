namespace ModeSync.Domain.Users;

/// <summary>Вхід на пристрої. Дані пристрою («Мої пристрої») додає задача 1.3.</summary>
public class UserSession
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastActiveAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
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
