namespace ModeSync.Domain.Users;

public enum SystemRole
{
    User,
    Admin,
}

/// <summary>Акаунт. Способи входу — окремо в <see cref="UserIdentity"/>, налаштування профілю додає задача 1.5.</summary>
public class User : Entity
{
    /// <summary>Завжди в нижньому регістрі.</summary>
    public required string Email { get; set; }

    public string? DisplayName { get; set; }

    public string? AvatarUrl { get; set; }

    public SystemRole SystemRole { get; set; }

    /// <summary><c>uk</c> або <c>en</c>.</summary>
    public string Language { get; set; } = "uk";

    public List<UserIdentity> Identities { get; } = [];
}
