namespace ModeSync.Domain.Power;

public enum PowerSourceType
{
    AlertsEnergy,
    CustomAdapter,
    CustomPage,
    ManualSchedule,
}

public enum PowerSourceStatus
{
    Ok,
    Failing,
    Disabled,
}

public enum PowerState
{
    On,
    Off,
    Unknown,
}

public enum OutageKind
{
    Definite,
    Possible,
}

/// <summary>
/// Джерело графіка відключень. Для alerts.energy — одне на територію (<see cref="Katottg"/>), спільне для всіх локацій.
/// </summary>
public class PowerSource : Entity
{
    public PowerSourceType Type { get; set; }

    public required string Name { get; set; }

    /// <summary>Код КАТОТТГ (<c>UA</c> + 17 цифр) для alerts.energy.</summary>
    public string? Katottg { get; set; }

    /// <summary>JSON-налаштування кастомних джерел.</summary>
    public string? Config { get; set; }

    public string? CheckUrl { get; set; }

    public int SyncIntervalMinutes { get; set; } = 15;

    public bool IsPublic { get; set; }

    public Guid? CreatedBy { get; set; }

    public PowerSourceStatus Status { get; set; }

    public DateTimeOffset? LastSuccessAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>Коли джерело востаннє завантажили.</summary>
    public DateTimeOffset? LastSyncedAt { get; set; }

    public int ConsecutiveFailures { get; set; }

    /// <summary>Коли графік востаннє справді змінився; давно без змін — попередження в журналі.</summary>
    public DateTimeOffset? LastChangedAt { get; set; }

    /// <summary>Коли перевірка змін попросила завантажити заново; більше за <see cref="LastSyncedAt"/> — чекає синхронізації.</summary>
    public DateTimeOffset? SyncRequestedAt { get; set; }
}

/// <param name="Start">Хвилини від 00:00 за місцевим часом джерела.</param>
/// <param name="End">Виключна межа, до 1440 (24:00).</param>
public sealed record OutageInterval(int Start, int End, OutageKind Kind);

/// <summary>
/// Графік однієї черги на один день: статус, інтервали й маска відомих півгодин. Знімки за минулі дні лишаються — це наша історія.
/// </summary>
public class PowerScheduleDay
{
    public Guid PowerSourceId { get; set; }

    public required string PowerGroup { get; set; }

    /// <summary>Оператор; порожній рядок, якщо джерело його не має (частина ключа).</summary>
    public string Initiator { get; set; } = "";

    public DateOnly Date { get; set; }

    public required string Status { get; set; }

    public List<OutageInterval> Intervals { get; set; } = [];

    /// <summary>24 значення: 0 — без відключення, 1 — уся година, 2 — перша половина, 3 — друга.</summary>
    public int[] Hourly { get; set; } = [];

    /// <summary>48 прапорців: для яких півгодин є дані.</summary>
    public bool[] KnownMask { get; set; } = [];

    public required string ContentHash { get; set; }

    public DateTimeOffset? SourceUpdatedAt { get; set; }

    public DateTimeOffset FetchedAt { get; set; }
}

/// <summary>Справжня зміна графіка черги: що додали й що скасували. Звідси беруться сповіщення «графік змінився».</summary>
public class PowerScheduleChange
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PowerSourceId { get; set; }

    public required string PowerGroup { get; set; }

    public string Initiator { get; set; } = "";

    public DateOnly Date { get; set; }

    public string? PreviousStatus { get; set; }

    public required string Status { get; set; }

    public List<OutageInterval> Added { get; set; } = [];

    public List<OutageInterval> Removed { get; set; } = [];

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Населений пункт з alerts.energy; довідник наповнюється лише тим, що шукали, і зберігається назавжди.</summary>
public class PowerSettlement
{
    public required string Katottg { get; set; }

    public required string Name { get; set; }

    public required string FullName { get; set; }

    public string? ParentKatottg { get; set; }

    public string? Category { get; set; }

    public int Level { get; set; }

    /// <summary>Батьківські території для підпису: «Львівська область, Львівський район».</summary>
    public string? AncestorsText { get; set; }
}

/// <summary>Кеш пошуку: повторний пошук того самого рядка не витрачає квоту.</summary>
public class PowerSettlementSearch
{
    public required string Query { get; set; }

    public List<string> Katottgs { get; set; } = [];

    public DateTimeOffset SearchedAt { get; set; }
}
