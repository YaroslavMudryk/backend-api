namespace ModeSync.Application;

/// <summary>Журнал дій адміністратора. Автор — поточний користувач.</summary>
public interface IAuditLog
{
    /// <summary>
    /// Додає запис у поточну одиницю роботи: він зберігається тим самим <c>SaveChanges</c>, що й зміна,
    /// тож зміна без запису аудиту (і навпаки) неможлива.
    /// </summary>
    void Record(string action, object? before, object? after, string? reason = null, Guid? targetUserId = null, string? targetRef = null);
}
