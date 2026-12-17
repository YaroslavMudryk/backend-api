using ModeSync.Domain.Alerts;
using ModeSync.Domain.Power;

namespace ModeSync.Domain.Locations;

/// <summary>Ролі в локації, від найменших прав до найбільших: порівнюються як числа.</summary>
public enum LocationRole
{
    Viewer,
    Member,
    Editor,
    Owner,
}

public enum HomeMode
{
    Followed,
    Muted,
}

/// <summary>
/// Локація (тенант): квартира, дача, офіс. Власник — учасник з роллю <see cref="LocationRole.Owner"/>.
/// </summary>
public class Location : Entity
{
    public required string Name { get; set; }

    public string? Address { get; set; }

    /// <summary>UID області чи громади alerts.in.ua для тривог.</summary>
    public string? RegionId { get; set; }

    public double? GeoLat { get; set; }

    public double? GeoLng { get; set; }

    public string? SettlementName { get; set; }

    public bool ShowWeather { get; set; } = true;

    /// <summary>Спільний колір (<c>#RRGGBB</c>); учасник може задати свій у <see cref="LocationMember.Color"/>.</summary>
    public string? Color { get; set; }

    public string? Icon { get; set; }

    /// <summary>IANA; у ньому рахуються дати справ і «сьогодні».</summary>
    public string TimeZone { get; set; } = "Europe/Kyiv";

    /// <summary>Джерело графіка відключень; <c>null</c> — лише ручне перемикання.</summary>
    public Guid? PowerSourceId { get; set; }

    /// <summary>Черга в межах джерела, наприклад <c>3.1</c>.</summary>
    public string? PowerGroup { get; set; }

    /// <summary>Оператор (<c>initiator</c> з alerts.energy), якщо на території їх кілька.</summary>
    public string? PowerInitiator { get; set; }

    public PowerState CurrentPowerState { get; set; } = PowerState.Unknown;

    public DateTimeOffset? PowerStateChangedAt { get; set; }

    /// <summary>До коли діє ручний стан світла; поки діє, графік його не перемикає.</summary>
    public DateTimeOffset? PowerStateManualUntil { get; set; }

    /// <summary>
    /// Джерело графіка не відповідає понад <c>30 хв</c>: локація на ручному режимі («Графік недоступний — оновлюйте вручну»),
    /// поки джерело не оживе.
    /// </summary>
    public bool PowerScheduleUnavailable { get; set; }

    /// <summary>Тривога в регіоні <see cref="RegionId"/> (UID alerts.in.ua); оновлюється за ≤15 с.</summary>
    public AlertState CurrentAlertState { get; set; }

    public DateTimeOffset? AlertStateChangedAt { get; set; }

    public List<Zone> Zones { get; } = [];
}

/// <summary>Кімната чи інший підпростір локації.</summary>
public class Zone : Entity, ILocationScoped
{
    public Guid LocationId { get; set; }

    public required string Name { get; set; }

    public string? Icon { get; set; }

    public int SortOrder { get; set; }

    public List<ZoneGroup> Groups { get; } = [];
}

/// <summary>Власний набір зон («Мокрі зони»). З <see cref="IncludesAll"/> охоплює всі зони, зокрема нові.</summary>
public class ZoneGroup : Entity, ILocationScoped
{
    public Guid LocationId { get; set; }

    public required string Name { get; set; }

    public bool IncludesAll { get; set; }

    public Guid CreatedBy { get; set; }

    /// <summary>Лише зони тієї ж локації; порожньо, коли <see cref="IncludesAll"/>.</summary>
    public List<Zone> Zones { get; } = [];
}

/// <summary>
/// Учасник локації з роллю й особистими налаштуваннями головного екрана.
/// Не підпадає під фільтр локацій: саме з учасників цей фільтр і будується.
/// </summary>
public class LocationMember : Entity
{
    public Guid LocationId { get; set; }

    public Location Location { get; set; } = null!;

    public Guid UserId { get; set; }

    public LocationRole Role { get; set; }

    public DateTimeOffset JoinedAt { get; set; }

    public HomeMode HomeMode { get; set; }

    public bool IsPinned { get; set; }

    public int SortOrder { get; set; }

    public string? Color { get; set; }

    public string? Icon { get; set; }

    public bool GeoSuggest { get; set; } = true;
}
