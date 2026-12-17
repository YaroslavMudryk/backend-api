using ModeSync.Domain.Tasks;

namespace ModeSync.Domain.Notifications;

public enum NotificationGroup
{
    Tasks,
    Events,
    Debts,
    Shopping,
    Social,
    Environment,
    Info,
    Sharing,
    System,
}

public enum DeliveryMode
{
    Instant,
    HourlyDigest,
    DailyDigest,
}

public enum NotificationPolicy
{
    Optional,

    /// <summary>Користувач не може вимкнути.</summary>
    Mandatory,

    /// <summary>Вимкнено глобально.</summary>
    Disabled,
}

public enum NotificationAudience
{
    User,
    Admin,
}

public enum DeliveryStatus
{
    Pending,

    /// <summary>Чекає кінця тихих годин або дайджесту.</summary>
    Deferred,
    Sent,
    Failed,
    Skipped,
}

public static class NotificationChannels
{
    public const string Push = "PUSH";

    public const string InApp = "IN_APP";

    public const string Email = "EMAIL";

    public static readonly string[] All = [Push, InApp, Email];
}

/// <summary>Тип сповіщення в каталозі; адмін змінює канали, режим і політику.</summary>
public class NotificationType
{
    public required string Key { get; set; }

    public NotificationGroup Group { get; set; }

    public List<string> DefaultChannels { get; set; } = [];

    public DeliveryMode DefaultDelivery { get; set; }

    public NotificationPolicy Policy { get; set; }

    /// <summary>Пробиває тихі години (тривога, важливі оголошення).</summary>
    public bool AllowedInQuietHours { get; set; }

    /// <summary>Тривога: гучно, проходить крізь паузу з «пропускати тривоги».</summary>
    public bool IsAlert { get; set; }

    public NotificationAudience Audience { get; set; }
}

/// <summary>Налаштування користувача для типу чи групи, загальне або для локації; <c>null</c> — успадкувати.</summary>
public class NotificationPreference
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public Guid? LocationId { get; set; }

    public string? TypeKey { get; set; }

    public NotificationGroup? Group { get; set; }

    public List<string>? Channels { get; set; }

    public DeliveryMode? Delivery { get; set; }

    public DateTimeOffset? MutedUntil { get; set; }

    /// <summary>Поріг типу (див. <see cref="NotificationThresholds"/>): хвилини до відключення або відсоток зміни курсу.</summary>
    public decimal? Threshold { get; set; }

    /// <summary>Встановив адміністратор.</summary>
    public bool SetByAdmin { get; set; }

    public bool LockedByAdmin { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public class UserNotificationSettings
{
    public Guid UserId { get; set; }

    public TimeOnly? QuietHoursStart { get; set; }

    public TimeOnly? QuietHoursEnd { get; set; }

    public TimeOnly DailyDigestTime { get; set; } = new(20, 0);

    /// <summary>Пауза акаунта; <see cref="DateTimeOffset.MaxValue"/> — «поки не ввімкну».</summary>
    public DateTimeOffset? PauseUntil { get; set; }

    public bool PauseAllowAlerts { get; set; } = true;

    /// <summary>Скільки сповіщень не надіслано через паузу — для підсумку після неї.</summary>
    public int PausedCount { get; set; }

    /// <summary>«Лише моє»: про справи й покупки — лише там, де я відповідальний.</summary>
    public bool OnlyMine { get; set; }

    public Guid? DefaultPresetId { get; set; }

    public Guid? AppliedPresetId { get; set; }

    public bool PresetModified { get; set; }

    public bool Paused(DateTimeOffset now) => PauseUntil > now;
}

/// <summary>Готовий профіль: перелік увімкнених типів. Системні (без власника) задає адмін.</summary>
public class NotificationPreset
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid? OwnerUserId { get; set; }

    public required string Name { get; set; }

    public string? NameEn { get; set; }

    public List<string> Types { get; set; } = [];

    public int SortOrder { get; set; }
}

/// <summary>Доставка сповіщення одним каналом (для push і спливаючих in-app — на конкретний пристрій).</summary>
public class NotificationDelivery
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid NotificationId { get; set; }

    public Guid UserId { get; set; }

    public required string Channel { get; set; }

    public Guid? SessionId { get; set; }

    public DeliveryStatus Status { get; set; }

    public string? Error { get; set; }

    public DateTimeOffset? ScheduledFor { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public int Attempts { get; set; }

    /// <summary>Текст дайджесту чи підсумку замість тексту сповіщення.</summary>
    public string? Title { get; set; }

    public string? Body { get; set; }
}

/// <summary>Профіль сповіщень пристрою: що показує саме він (push і спливаючі in-app). Центр сповіщень — завжди все.</summary>
public interface IDeviceNotificationProfile
{
    /// <summary><c>null</c> — усе, що ввімкнено в загальних налаштуваннях.</summary>
    List<string>? NotifyTypes { get; set; }

    Guid? NotifyPresetId { get; set; }

    bool NotifyPresetModified { get; set; }

    DateTimeOffset? PauseUntil { get; set; }

    bool PauseAllowAlerts { get; set; }
}

public static class DeviceProfiles
{
    public static void Apply(this IDeviceNotificationProfile device, NotificationPreset preset) =>
        (device.NotifyTypes, device.NotifyPresetId, device.NotifyPresetModified) = ([.. preset.Types], preset.Id, false);

    /// <summary>Ручна правка після профілю — позначка «змінено».</summary>
    public static void Set(this IDeviceNotificationProfile device, IEnumerable<string> allTypes, string type, bool enabled)
    {
        var types = device.NotifyTypes ?? [.. allTypes];
        types.Remove(type);
        if (enabled)
        {
            types.Add(type);
        }

        device.NotifyTypes = types;
        device.NotifyPresetModified = device.NotifyPresetId is not null;
    }

    public static bool Shows(this IDeviceNotificationProfile device, NotificationType type, DateTimeOffset now)
    {
        var mandatory = type.Policy == NotificationPolicy.Mandatory;
        if (device.PauseUntil > now && !(device.PauseAllowAlerts && (type.IsAlert || mandatory)))
        {
            return false;
        }

        return mandatory || device.NotifyTypes is null || device.NotifyTypes.Contains(type.Key);
    }
}

public enum Decision
{
    Send,
    Defer,
    Skip,
}

public sealed record Outcome(Decision Decision, DateTimeOffset? At = null, string? Reason = null);

/// <summary>Рішення «надіслати / відкласти / пропустити» для одного каналу одного користувача.</summary>
public static class NotificationRules
{
    /// <param name="channelEnabled">Канал увімкнено за правилами «локація → загальне → за замовчуванням».</param>
    /// <param name="forceInQuietHours">Нагадування з позначкою «навіть у тихі години».</param>
    public static Outcome Decide(
        NotificationType type, bool channelEnabled, DeliveryMode delivery, DateTimeOffset? mutedUntil, UserNotificationSettings settings,
        TimeZoneInfo zone, DateTimeOffset now, bool forceInQuietHours = false)
    {
        if (type.Policy == NotificationPolicy.Disabled)
        {
            return new(Decision.Skip, Reason: "disabled");
        }

        var mandatory = type.Policy == NotificationPolicy.Mandatory;
        var urgent = mandatory || type.IsAlert;
        if (!channelEnabled && !mandatory)
        {
            return new(Decision.Skip, Reason: "channel_off");
        }

        if (mutedUntil > now && !urgent)
        {
            return new(Decision.Skip, Reason: "muted");
        }

        if (settings.Paused(now) && !(settings.PauseAllowAlerts && urgent))
        {
            return new(Decision.Skip, Reason: "paused");
        }

        var at = now;
        if (!urgent)
        {
            at = delivery switch
            {
                DeliveryMode.HourlyDigest => new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(1),
                DeliveryMode.DailyDigest => NextLocal(settings.DailyDigestTime, zone, now),
                _ => now,
            };
        }

        if (QuietEnd(settings, zone, at) is { } end && !(urgent || type.AllowedInQuietHours || forceInQuietHours))
        {
            at = end;
        }

        return at > now ? new(Decision.Defer, at) : new(Decision.Send);
    }

    /// <summary>Кінець тихих годин, якщо <paramref name="at"/> у них; інакше <c>null</c>. Проміжок може переходити через північ.</summary>
    public static DateTimeOffset? QuietEnd(UserNotificationSettings s, TimeZoneInfo zone, DateTimeOffset at)
    {
        if (s.QuietHoursStart is not { } start || s.QuietHoursEnd is not { } end || start == end)
        {
            return null;
        }

        var time = LocalTime.TimeOf(at, zone);
        var inside = start < end ? time >= start && time < end : time >= start || time < end;
        return inside ? NextLocal(end, zone, at) : null;
    }

    private static DateTimeOffset NextLocal(TimeOnly time, TimeZoneInfo zone, DateTimeOffset after)
    {
        var date = LocalTime.DateOf(after, zone);
        var at = LocalTime.ToUtc(date, time, zone);
        return at > after ? at : LocalTime.ToUtc(date.AddDays(1), time, zone);
    }
}

/// <summary>Пороги сповіщень: «за скільки хвилин до відключення» і «на скільки відсотків змінився курс».</summary>
public static class NotificationThresholds
{
    public const string PowerOffSoon = "power.off_soon";

    public const string FxChanged = "fx.changed";

    /// <summary>Типи з порогом: значення за замовчуванням і межі.</summary>
    public static readonly IReadOnlyDictionary<string, (decimal Default, decimal Min, decimal Max)> Types = new Dictionary<string, (decimal, decimal, decimal)>
    {
        [PowerOffSoon] = (30, 5, 240),
        [FxChanged] = (1, 0.1m, 20),
    };

    /// <summary>Поріг людини: спершу для локації, далі загальний, далі за замовчуванням.</summary>
    public static decimal For(IEnumerable<NotificationPreference> prefs, string typeKey, Guid? locationId = null)
    {
        var mine = prefs.Where(p => p.TypeKey == typeKey && p.Threshold is not null).ToList();
        return (locationId is null ? null : mine.FirstOrDefault(p => p.LocationId == locationId)?.Threshold)
            ?? mine.FirstOrDefault(p => p.LocationId is null)?.Threshold
            ?? Types[typeKey].Default;
    }
}
