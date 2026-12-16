namespace ModeSync.Domain.Users;

public enum SecurityEventType
{
    SignIn,
    SignInNewDevice,
    SignOut,
    SessionRevoked,
    AllSessionsRevoked,
    IdentityLinked,
    IdentityUnlinked,
    RecoveryLinkCreated,
    RecoveryUsed,
    AccountBlocked,
    AccountUnblocked,
    SettingsReset,
    DataExported,
    SystemRoleChanged,
}

public enum SecurityActor
{
    User,
    Admin,
    System,
}

/// <summary>Запис журналу безпеки акаунта.</summary>
public class SecurityEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public SecurityEventType Type { get; set; }

    public SecurityActor Actor { get; set; }

    public Guid? ActorId { get; set; }

    public Guid? SessionId { get; set; }

    /// <summary>IP дії користувача; стирається через 30 днів.</summary>
    public System.Net.IPAddress? Ip { get; set; }

    public string? IpCountry { get; set; }

    public string? IpCity { get; set; }

    /// <summary>JSON, наприклад <c>{"reason":"refresh_token_reuse"}</c>.</summary>
    public string? Details { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
