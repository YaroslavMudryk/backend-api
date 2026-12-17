namespace ModeSync.Domain.Users;

public enum SystemRole
{
    User,
    Admin,
}

public enum UserStatus
{
    Active,
    Blocked,

    /// <summary>Акаунт видалено: особисті дані стерто, рядок лишається, щоб спільні записи інших не втратили автора.</summary>
    Deleted,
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

    /// <summary>Порядок блоків P3–P6 на «Сьогодні» (<see cref="UserSettings.HomeBlocks"/>); порожній — стандартний.</summary>
    public List<string> HomeLayout { get; set; } = [];

    public FxSource FxSource { get; set; }

    public FxRateSide FxRateSide { get; set; }

    /// <summary>Від якого часу дня рахуються нагадування про події на весь день.</summary>
    public TimeOnly AllDayReminderTime { get; set; } = new(9, 0);

    /// <summary>Типові нагадування (хвилин до початку) для нових подій, справ з терміном і боргів з датою повернення.</summary>
    public List<int> DefaultEventReminders { get; set; } = [1440, 60];

    public List<int> DefaultTaskReminders { get; set; } = [60];

    public List<int> DefaultDebtReminders { get; set; } = [1440];

    /// <summary>Просити мене підтвердити, коли боржник позначає погашення.</summary>
    public bool RequireRepaymentConfirmation { get; set; } = true;

    /// <summary>Сповіщати про вхід з нового пристрою.</summary>
    public bool NotifyNewSignIn { get; set; } = true;

    public UserStatus Status { get; set; }

    public string? BlockedReason { get; set; }

    /// <summary><c>null</c> — безстроково.</summary>
    public DateTimeOffset? BlockedUntil { get; set; }

    /// <summary>Адмін, який заблокував.</summary>
    public Guid? BlockedBy { get; set; }

    /// <summary>Латиниця, цифри, <c>_</c> і <c>.</c>, 3–30 символів, у нижньому регістрі.</summary>
    public string? Username { get; set; }

    public DateTimeOffset? UsernameChangedAt { get; set; }

    /// <summary>Чи знаходять людину за username (за точним email — завжди).</summary>
    public bool DiscoverableByUsername { get; set; } = true;

    /// <summary>Поточна локація й кімната (контекст «де я зараз»).</summary>
    public Guid? ActiveLocationId { get; set; }

    public Guid? ActiveZoneId { get; set; }

    public List<UserIdentity> Identities { get; } = [];

    /// <summary>Блок зі сплилим терміном уже не діє, навіть якщо <c>UnblockAccountsJob</c> ще його не зняв.</summary>
    public bool IsBlocked(DateTimeOffset now) => Status == UserStatus.Blocked && (BlockedUntil is null || BlockedUntil > now);
}
