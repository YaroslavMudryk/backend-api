namespace ModeSync.Domain;

/// <summary>
/// Базова сутність: спільні поля синхронізованих записів (modesync.md, розділи 11–12).
/// Часові поля й версію заповнює інтерцептор SaveChanges, не код модулів.
/// </summary>
public abstract class Entity
{
    /// <summary>UUID v7; клієнт може створити запис офлайн зі своїм id.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Зростає на 1 з кожною збереженою зміною; токен конкурентності.</summary>
    public long Version { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    /// <summary>М'яке видалення («надгробок»).</summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>Сутність, що належить локації (тенанту). Видна лише учасникам цієї локації.</summary>
public interface ILocationScoped
{
    Guid LocationId { get; }
}
