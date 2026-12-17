namespace ModeSync.Domain.Users;

public enum ThemeMode
{
    System,
    Light,
    Dark,
    Schedule,
}

public enum ThemeSchedule
{
    /// <summary>Свої години: <see cref="User.ThemeDarkFrom"/> і <see cref="User.ThemeLightFrom"/>.</summary>
    Custom,

    /// <summary>За сходом і заходом сонця.</summary>
    Sun,
}

public enum CommentSort
{
    OldestFirst,
    NewestFirst,
}

public enum TimeFormat
{
    H24,
    H12,
}

public enum WeekStart
{
    Mon,
    Sun,
}

public enum NumberFormat
{
    /// <summary>1 240,50</summary>
    SpaceComma,

    /// <summary>1,240.50</summary>
    CommaDot,
}

public enum DateFormat
{
    /// <summary>16.12.2026</summary>
    DmyDot,

    /// <summary>2026-12-16</summary>
    Iso,
}

public enum FxSource
{
    Nbu,
    PrivatCash,
    PrivatCard,
    Mono,
}

public enum FxRateSide
{
    Official,
    Buy,
    Sell,
    Mid,
}

/// <summary>Групи для «Скинути налаштування». Мова, часовий пояс і профіль не скидаються.</summary>
public enum SettingsGroup
{
    Notifications,
    Appearance,
    Formats,

    /// <summary>Головний екран: порядок блоків.</summary>
    Home,
    All,
}

public static class UserSettings
{
    public const string DefaultTimezone = "Europe/Kyiv";
    public const string DefaultCurrency = "UAH";
    public const int MaxFavoriteCurrencies = 10;

    public static IReadOnlyList<string> DefaultFavoriteCurrencies { get; } = ["USD", "EUR"];

    /// <summary>Повертає стандартні значення вибраних груп.</summary>
    /// <summary>Блоки правої колонки «Сьогодні», порядок яких можна змінити: P6 погода й курси, P3 інші локації, P4–P5 «Потребує уваги».</summary>
    public static readonly IReadOnlyList<string> HomeBlocks = ["WEATHER_RATES", "OTHER_LOCATIONS", "ATTENTION"];

    public static void Reset(User user, IReadOnlyCollection<SettingsGroup> groups)
    {
        bool Has(SettingsGroup group) => groups.Contains(group) || groups.Contains(SettingsGroup.All);

        if (Has(SettingsGroup.Notifications))
        {
            user.NotifyNewSignIn = true;
            user.RequireRepaymentConfirmation = true;
        }

        if (Has(SettingsGroup.Appearance))
        {
            user.ThemeMode = ThemeMode.System;
            user.ThemeSchedule = null;
            user.ThemeDarkFrom = null;
            user.ThemeLightFrom = null;
            user.CommentSort = CommentSort.OldestFirst;
        }

        if (Has(SettingsGroup.Formats))
        {
            user.TimeFormat = TimeFormat.H24;
            user.WeekStart = WeekStart.Mon;
            user.NumberFormat = NumberFormat.SpaceComma;
            user.DateFormat = DateFormat.DmyDot;
            user.DefaultCurrency = DefaultCurrency;
            user.FavoriteCurrencies = [.. DefaultFavoriteCurrencies];
            user.FxSource = FxSource.Nbu;
            user.FxRateSide = FxRateSide.Official;
        }

        if (Has(SettingsGroup.Home))
        {
            user.HomeLayout = [];
        }
    }

    /// <summary>
    /// Перевіряє тему: для <see cref="ThemeMode.Schedule"/> потрібен графік, для <see cref="ThemeSchedule.Custom"/> —
    /// обидва часи, різні. Повертає поле й код помилки або <c>null</c>.
    /// </summary>
    public static (string Field, string Error)? ValidateTheme(ThemeMode mode, ThemeSchedule? schedule, TimeOnly? darkFrom, TimeOnly? lightFrom)
    {
        if (mode != ThemeMode.Schedule)
        {
            return null;
        }

        if (schedule is null)
        {
            return ("theme_schedule", "required");
        }

        if (schedule == ThemeSchedule.Sun)
        {
            return null;
        }

        if (darkFrom is null)
        {
            return ("theme_dark_from", "required");
        }

        if (lightFrom is null)
        {
            return ("theme_light_from", "required");
        }

        return darkFrom == lightFrom ? ("theme_light_from", "must_differ_from_dark") : null;
    }

    /// <summary>Час графіка — лише <c>HH:mm</c> (хвилини, без секунд).</summary>
    public static bool TryParseTime(string? value, out TimeOnly time)
    {
        time = default;

        // TryParseExact приймає й «24:00», тому спершу перевіряємо вигляд.
        return value is { Length: 5 } && value[0] is >= '0' and <= '2' && !value.StartsWith("24", StringComparison.Ordinal)
            && TimeOnly.TryParseExact(value, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out time);
    }
}
