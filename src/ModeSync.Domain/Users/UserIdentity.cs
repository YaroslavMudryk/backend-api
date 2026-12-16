namespace ModeSync.Domain.Users;

public enum IdentityProvider
{
    Google,
}

/// <summary>Спосіб входу. Унікальний за (<see cref="Provider"/>, <see cref="Subject"/>); видаляється фізично.</summary>
public class UserIdentity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public User User { get; set; } = null!;

    public IdentityProvider Provider { get; set; }

    /// <summary><c>sub</c> з Google ID token.</summary>
    public required string Subject { get; set; }

    public string? Email { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastUsedAt { get; set; }
}
