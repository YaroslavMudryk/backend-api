namespace ModeSync.Application;

/// <summary>
/// Хто виконує поточний запит або задачу (scoped). Заповнюється автентифікацією (етап 1)
/// або фоновою задачею. Порожній — анонімний запит: дані локацій недоступні.
/// </summary>
public sealed class CurrentUser
{
    public Guid? UserId { get; set; }

    /// <summary>Сесія (пристрій), з якої прийшов запит.</summary>
    public Guid? SessionId { get; set; }

    /// <summary>Мова з профілю (<c>uk</c> / <c>en</c>); має пріоритет над <c>Accept-Language</c>.</summary>
    public string? Language { get; set; }

    /// <summary>Локації, учасником яких є користувач. Лише їхні дані проходять фільтр запитів.</summary>
    public IReadOnlyCollection<Guid> LocationIds { get; set; } = [];

    /// <summary>Офлайн-операція, що зараз застосовується: потрапляє в журнал змін.</summary>
    public Guid? OpId { get; set; }

    public Guid? DeviceId { get; set; }

    /// <summary>Запит іде з токена «Перегляд як користувач»: лише читання, без слідів у даних користувача.</summary>
    public Guid? ImpersonationId { get; set; }

    public DateTimeOffset? ClientTs { get; set; }
}
