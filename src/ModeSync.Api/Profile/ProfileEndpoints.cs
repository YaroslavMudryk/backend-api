using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Auth;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Profile;

/// <summary>Профіль і налаштування. Часи графіка теми — рядки <c>HH:mm</c>.</summary>
public sealed record ProfileResponse(
    Guid Id,
    string Email,
    string? DisplayName,
    string? AvatarUrl,
    string? Username,
    bool DiscoverableByUsername,
    DateTimeOffset? UsernameChangeableAt,
    SystemRole SystemRole,
    string Language,
    string Timezone,
    ThemeMode ThemeMode,
    ThemeSchedule? ThemeSchedule,
    string? ThemeDarkFrom,
    string? ThemeLightFrom,
    CommentSort CommentSort,
    TimeFormat TimeFormat,
    WeekStart WeekStart,
    NumberFormat NumberFormat,
    DateFormat DateFormat,
    string DefaultCurrency,
    IReadOnlyList<string> FavoriteCurrencies,
    FxSource FxSource,
    FxRateSide FxRateSide,
    bool NotifyNewSignIn,
    bool RequireRepaymentConfirmation,
    Guid? ActiveLocationId,
    Guid? ActiveZoneId,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> HomeLayout)
{
    public static ProfileResponse From(User u) => new(
        u.Id, u.Email, u.DisplayName, u.AvatarUrl, u.Username, u.DiscoverableByUsername,
        u.UsernameChangedAt + ProfileEndpoints.UsernameChangeInterval, u.SystemRole, u.Language, u.Timezone,
        u.ThemeMode, u.ThemeSchedule, u.ThemeDarkFrom?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), u.ThemeLightFrom?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        u.CommentSort, u.TimeFormat, u.WeekStart, u.NumberFormat, u.DateFormat,
        u.DefaultCurrency, u.FavoriteCurrencies, u.FxSource, u.FxRateSide, u.NotifyNewSignIn, u.RequireRepaymentConfirmation, u.ActiveLocationId, u.ActiveZoneId, u.CreatedAt,
        u.HomeLayout.Count > 0 ? u.HomeLayout : UserSettings.HomeBlocks);
}

/// <summary>Змінюються лише передані поля. Порожній <c>display_name</c> прибирає ім'я.</summary>
public sealed record UpdateProfileRequest(
    string? DisplayName = null,
    string? Username = null,
    bool? DiscoverableByUsername = null,
    string? Language = null,
    string? Timezone = null,
    ThemeMode? ThemeMode = null,
    ThemeSchedule? ThemeSchedule = null,
    string? ThemeDarkFrom = null,
    string? ThemeLightFrom = null,
    CommentSort? CommentSort = null,
    TimeFormat? TimeFormat = null,
    WeekStart? WeekStart = null,
    NumberFormat? NumberFormat = null,
    DateFormat? DateFormat = null,
    string? DefaultCurrency = null,
    IReadOnlyList<string>? FavoriteCurrencies = null,
    FxSource? FxSource = null,
    FxRateSide? FxRateSide = null,
    bool? NotifyNewSignIn = null,
    bool? RequireRepaymentConfirmation = null,
    IReadOnlyList<string>? HomeLayout = null);

public sealed record ResetSettingsRequest(IReadOnlyList<SettingsGroup>? Groups);

/// <param name="ZoneId">Кімната цієї локації; без неї — уся локація.</param>
public sealed record ContextSwitchRequest(Guid? LocationId, Guid? ZoneId = null);

public static partial class ProfileEndpoints
{
    public const int DisplayNameMaxLength = 100;

    /// <summary>Username можна змінювати раз на 30 днів.</summary>
    public static readonly TimeSpan UsernameChangeInterval = TimeSpan.FromDays(30);

    public static void MapProfileEndpoints(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me").WithTags("Account");
        me.MapGet("/", Get);
        me.MapPatch("/", Update);
        me.MapPost("/settings/reset", Reset);
        api.MapPost("/context/switch", SwitchContext).WithTags("Account");
    }

    private static async Task<ProfileResponse> Get(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        ProfileResponse.From(await db.Users.SingleAsync(u => u.Id == me.UserId, ct));

    private static async Task<ProfileResponse> Update(UpdateProfileRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var user = await db.Users.SingleAsync(u => u.Id == me.UserId, ct);
        var errors = new Dictionary<string, string[]>();
        void Fail(string field, string error) => errors[field] = [error];

        if (request.DisplayName is not null)
        {
            var name = request.DisplayName.Trim();
            if (name.Length > DisplayNameMaxLength)
            {
                Fail("display_name", $"max_length:{DisplayNameMaxLength}");
            }

            user.DisplayName = name.Length == 0 ? null : name;
        }

        user.DiscoverableByUsername = request.DiscoverableByUsername ?? user.DiscoverableByUsername;
        if (request.Username is not null && request.Username.Trim().ToLowerInvariant() is var username && username != user.Username)
        {
            var now = time.GetUtcNow();
            if (!UsernamePattern().IsMatch(username))
            {
                Fail("username", "pattern:a-z0-9_.{3,30}");
            }
            else if (user.UsernameChangedAt + UsernameChangeInterval > now)
            {
                throw new AppException(ErrorKind.Conflict, "username_change_too_soon", extensions: new Dictionary<string, object?>
                {
                    ["changeable_at"] = user.UsernameChangedAt + UsernameChangeInterval,
                });
            }
            else if (await db.Users.AnyAsync(u => u.Username == username && u.Id != user.Id, ct))
            {
                throw new AppException(ErrorKind.Conflict, "username_taken");
            }

            (user.Username, user.UsernameChangedAt) = (username, now);
        }

        if (request.Language is not null)
        {
            if (!Messages.Languages.Contains(request.Language))
            {
                Fail("language", "unsupported");
            }

            user.Language = request.Language;
        }

        if (request.Timezone is not null)
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(request.Timezone, out var zone) || !zone.HasIanaId)
            {
                Fail("timezone", "unknown_iana_timezone");
            }

            user.Timezone = request.Timezone;
        }

        if (request.ThemeMode is { } mode)
        {
            user.ThemeMode = mode;
            if (mode != ThemeMode.Schedule)
            {
                (user.ThemeSchedule, user.ThemeDarkFrom, user.ThemeLightFrom) = (null, null, null);
            }
        }

        user.ThemeSchedule = request.ThemeSchedule ?? user.ThemeSchedule;
        user.ThemeDarkFrom = Time(request.ThemeDarkFrom, "theme_dark_from") ?? user.ThemeDarkFrom;
        user.ThemeLightFrom = Time(request.ThemeLightFrom, "theme_light_from") ?? user.ThemeLightFrom;
        if (user.ThemeSchedule == ThemeSchedule.Sun)
        {
            (user.ThemeDarkFrom, user.ThemeLightFrom) = (null, null);
        }

        if (UserSettings.ValidateTheme(user.ThemeMode, user.ThemeSchedule, user.ThemeDarkFrom, user.ThemeLightFrom) is var (field, error)
            && !errors.ContainsKey(field))
        {
            Fail(field, error);
        }

        user.CommentSort = request.CommentSort ?? user.CommentSort;
        user.TimeFormat = request.TimeFormat ?? user.TimeFormat;
        user.WeekStart = request.WeekStart ?? user.WeekStart;
        user.NumberFormat = request.NumberFormat ?? user.NumberFormat;
        user.DateFormat = request.DateFormat ?? user.DateFormat;
        user.FxSource = request.FxSource ?? user.FxSource;
        user.FxRateSide = request.FxRateSide ?? user.FxRateSide;
        user.NotifyNewSignIn = request.NotifyNewSignIn ?? user.NotifyNewSignIn;
        user.RequireRepaymentConfirmation = request.RequireRepaymentConfirmation ?? user.RequireRepaymentConfirmation;

        if (request.DefaultCurrency is not null)
        {
            if (!CurrencyCode().IsMatch(request.DefaultCurrency))
            {
                Fail("default_currency", "iso_4217");
            }

            user.DefaultCurrency = request.DefaultCurrency;
        }

        if (request.HomeLayout is { } layout)
        {
            if (layout.Count != UserSettings.HomeBlocks.Count || !UserSettings.HomeBlocks.All(layout.Contains))
            {
                Fail("home_layout", "must_list_every_block");
            }

            user.HomeLayout = [.. layout];
        }

        if (request.FavoriteCurrencies is not null)
        {
            var codes = request.FavoriteCurrencies.Distinct().ToList();
            if (codes.Count > UserSettings.MaxFavoriteCurrencies)
            {
                Fail("favorite_currencies", $"max_items:{UserSettings.MaxFavoriteCurrencies}");
            }
            else if (!codes.All(CurrencyCode().IsMatch))
            {
                Fail("favorite_currencies", "iso_4217");
            }

            user.FavoriteCurrencies = codes;
        }

        if (errors.Count > 0)
        {
            throw new AppException(ErrorKind.Validation, "validation_failed", errors: errors);
        }

        await db.SaveChangesAsync(ct);
        return ProfileResponse.From(user);

        TimeOnly? Time(string? value, string name)
        {
            if (value is null)
            {
                return null;
            }

            if (!UserSettings.TryParseTime(value, out var time))
            {
                Fail(name, "time_hh_mm");
                return null;
            }

            return time;
        }
    }

    /// <summary>Повертає стандартні значення вибраних груп; справи, витрати та інші дані не зачіпає.</summary>
    private static async Task<ProfileResponse> Reset(
        ResetSettingsRequest request, ModeSyncDbContext db, CurrentUser me, SecurityJournal journal, CancellationToken ct)
    {
        if (request.Groups is not { Count: > 0 } groups)
        {
            throw new AppException(ErrorKind.Validation, "validation_failed",
                errors: new Dictionary<string, string[]> { ["groups"] = ["required"] });
        }

        var user = await db.Users.SingleAsync(u => u.Id == me.UserId, ct);
        UserSettings.Reset(user, groups);
        journal.Record(user.Id, SecurityEventType.SettingsReset, me.SessionId, new { Groups = groups.Distinct() });
        await db.SaveChangesAsync(ct);
        return ProfileResponse.From(user);
    }

    /// <summary>Перемикання активної локації й кімнати («де я зараз»).</summary>
    private static async Task<ProfileResponse> SwitchContext(ContextSwitchRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        if (request.LocationId is not { } locationId)
        {
            throw new AppException(ErrorKind.Validation, "validation_failed",
                errors: new Dictionary<string, string[]> { ["location_id"] = ["required"] });
        }

        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Viewer, ct);
        if (request.ZoneId is { } zoneId && !await db.Zones.AnyAsync(z => z.Id == zoneId && z.LocationId == locationId, ct))
        {
            throw new AppException(ErrorKind.NotFound, "zone_not_found");
        }

        var user = await db.Users.SingleAsync(u => u.Id == me.UserId, ct);
        (user.ActiveLocationId, user.ActiveZoneId) = (locationId, request.ZoneId);
        await db.SaveChangesAsync(ct);
        return ProfileResponse.From(user);
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyCode();

    [GeneratedRegex("^[a-z0-9_.]{3,30}$")]
    private static partial Regex UsernamePattern();
}
