using System.Text.Json.Nodes;

namespace ModeSync.Domain.Sync;

/// <summary>Тип поля для злиття (розділ 11): від нього залежить, що буде, коли поле змінили обоє.</summary>
public enum SyncFieldKind
{
    /// <summary>Розклад, термін, видимість: остання зміна, що дійшла на сервер, перемагає.</summary>
    Setting,

    /// <summary>Назва, опис, нотатки: різні значення — конфлікт.</summary>
    Text,

    /// <summary>Суми й курси: ніколи не перезаписуються автоматично.</summary>
    Money,

    /// <summary>Кількість у покупках: обоє змінили — конфлікт.</summary>
    Quantity,

    /// <summary>«Виконано / куплено»: виконання перемагає.</summary>
    Completion,

    /// <summary>Дробові індекси порядку: без конфліктів.</summary>
    Order,
}

public enum SyncDecision
{
    /// <summary>Застосувати значення клієнта.</summary>
    Apply,

    /// <summary>Лишити серверне (нічого не робити).</summary>
    Keep,

    /// <summary>Не застосовувати, створити конфлікт для ручного вирішення.</summary>
    Conflict,
}

public static class SyncMerge
{
    /// <summary>
    /// Рішення для одного поля. <paramref name="serverChanged"/> — поле змінювалось на сервері після версії, від якої редагував клієнт
    /// (тричастинне злиття: база, сервер, клієнт).
    /// </summary>
    public static SyncDecision Decide(SyncFieldKind kind, bool serverChanged, JsonNode? client, JsonNode? server)
    {
        if (JsonNode.DeepEquals(client, server))
        {
            return SyncDecision.Keep;
        }

        if (!serverChanged)
        {
            return SyncDecision.Apply;
        }

        return kind switch
        {
            SyncFieldKind.Setting or SyncFieldKind.Order => SyncDecision.Apply,
            SyncFieldKind.Completion => IsDone(client) ? SyncDecision.Apply : SyncDecision.Keep,
            _ => SyncDecision.Conflict,
        };
    }

    private static bool IsDone(JsonNode? value) => value?.GetValueKind() switch
    {
        System.Text.Json.JsonValueKind.True => true,
        System.Text.Json.JsonValueKind.String => value.GetValue<string>() is "DONE" or "BOUGHT",
        _ => false,
    };
}

public enum SyncConflictKind
{
    FieldConflict,
    EditDeleted,
    DeleteEdited,
    ParentDeleted,
    Duplicate,
}

public enum SyncConflictStatus
{
    Open,
    Resolved,
    AutoClosed,
}

public enum SyncResolution
{
    KeepMine,
    KeepServer,
    Merged,
}

/// <summary>Офлайн-зміна, яку не можна злити автоматично: поки не вирішено, всі бачать серверну версію.</summary>
public class SyncConflict
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string EntityType { get; set; }

    public Guid EntityId { get; set; }

    public Guid? LocationId { get; set; }

    public Guid UserId { get; set; }

    public SyncConflictKind Kind { get; set; }

    public List<string> Fields { get; set; } = [];

    public string? BaseValues { get; set; }

    public string? ServerValues { get; set; }

    public string? ClientValues { get; set; }

    public SyncConflictStatus Status { get; set; }

    public SyncResolution? Resolution { get; set; }

    public Guid? ResolvedBy { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }
}

public enum SyncOpStatus
{
    Applied,
    Conflict,
    Rejected,
}

/// <summary>Оброблена операція клієнта: повтор того самого <c>op_id</c> повертає збережений результат і нічого не змінює.</summary>
public class SyncOp
{
    public Guid OpId { get; set; }

    public Guid UserId { get; set; }

    public SyncOpStatus Status { get; set; }

    public Guid? EntityId { get; set; }

    public long? Version { get; set; }

    public Guid? ConflictId { get; set; }

    public string? ErrorCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
