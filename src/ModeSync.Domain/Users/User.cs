namespace ModeSync.Domain.Users;

public enum SystemRole
{
    User,
    Admin,
}

/// <summary>Акаунт і його налаштування (синхронні між пристроями). Способи входу — окремо в <see cref="UserIdentity"/>.</summary>
public class User : Entity
{
    /// <summary>Завжди в нижньому регістрі.</summary>
    public required string Email { get; set; }

    public string? DisplayName { get; set; }

    public string? AvatarUrl { get; set; }

    public SystemRole SystemRole { get; set; }

    /// <summary><c>uk</c> або <c>en</c>.</summary>
    public string Language { get; set; } = "uk";

    /// <summary>IANA, наприклад <c>Europe/Kyiv</c>.</summary>
    public string Timezone { get; set; } = UserSettings.DefaultTimezone;

    public ThemeMode ThemeMode { get; set; }

    public ThemeSchedule? ThemeSchedule { get; set; }

    public TimeOnly? ThemeDarkFrom { get; set; }

    public TimeOnly? ThemeLightFrom { get; set; }

    public CommentSort CommentSort { get; set; }

    public TimeFormat TimeFormat { get; set; }

    public WeekStart WeekStart { get; set; }

    public NumberFormat NumberFormat { get; set; }

    public DateFormat DateFormat { get; set; }

    /// <summary>ISO 4217.</summary>
    public string DefaultCurrency { get; set; } = UserSettings.DefaultCurrency;

    /// <summary>Валюти на екрані курсів.</summary>
    public List<string> FavoriteCurrencies { get; set; } = [.. UserSettings.DefaultFavoriteCurrencies];

    public FxSource FxSource { get; set; }

    public FxRateSide FxRateSide { get; set; }

    /// <summary>Сповіщати про вхід з нового пристрою.</summary>
    public bool NotifyNewSignIn { get; set; } = true;

    public List<UserIdentity> Identities { get; } = [];
}
