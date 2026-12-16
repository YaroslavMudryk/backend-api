namespace ModeSync.Domain.Sync;

/// <summary>
/// Журнал змін синхронізованих записів: курсор синхронізації (<see cref="Seq"/>), джерело SSE-подій і «Що нового».
/// Пишеться в тій самій транзакції, що й зміна.
/// </summary>
public class EntityChange
{
    public const int RetentionDays = 90;

    public long Seq { get; set; }

    /// <summary><c>task.updated</c>, <c>location.state_changed</c>…</summary>
    public required string Type { get; set; }

    /// <summary><c>task</c>, <c>location</c>, <c>zone</c>…</summary>
    public required string EntityType { get; set; }

    public Guid EntityId { get; set; }

    public Guid? LocationId { get; set; }

    public long Version { get; set; }

    /// <summary><c>{ "поле": { "old": …, "new": … } }</c> для змін; <c>null</c> для створення й видалення.</summary>
    public string? Changes { get; set; }

    /// <summary>Видно не всім учасникам локації (приватна справа чи справа для відповідальних): права перевіряються при доставці.</summary>
    public bool Restricted { get; set; }

    /// <summary>Користувач, якого стосується запис (учасник локації): отримує подію, навіть якщо вже не в локації.</summary>
    public Guid? RelatedUserId { get; set; }

    public Guid? OpId { get; set; }

    /// <summary>Хто зробив зміну.</summary>
    public Guid? UserId { get; set; }

    public Guid? DeviceId { get; set; }

    public DateTimeOffset? ClientTs { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>До якого моменту користувач переглянув «Що нового» в локації; спільне для всіх його пристроїв.</summary>
public class SeenMarker
{
    public Guid UserId { get; set; }

    public Guid LocationId { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }
}
