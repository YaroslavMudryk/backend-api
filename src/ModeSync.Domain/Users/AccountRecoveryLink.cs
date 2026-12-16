namespace ModeSync.Domain.Users;

/// <summary>
/// Одноразове посилання відновлення доступу, яке створює адмін: діє 24 год, за ним користувач входить
/// іншим Google-акаунтом і той прив'язується. Сам токен показується один раз, зберігається лише SHA-256.
/// </summary>
public class AccountRecoveryLink
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public User User { get; set; } = null!;

    /// <summary>Адмін.</summary>
    public Guid CreatedBy { get; set; }

    public required string TokenHash { get; set; }

    public required string Reason { get; set; }

    public string? SentToEmail { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? UsedAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }
}
