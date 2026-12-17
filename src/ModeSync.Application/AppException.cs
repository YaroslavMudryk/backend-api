namespace ModeSync.Application;

/// <summary>Категорія помилки; API перетворює її на HTTP-статус.</summary>
public enum ErrorKind
{
    /// <summary>422: дані запиту не пройшли перевірку.</summary>
    Validation,

    /// <summary>404: запису немає або він у чужій локації (не розкриваємо, що він існує).</summary>
    NotFound,

    /// <summary>401: потрібен (інший) вхід.</summary>
    Unauthorized,

    /// <summary>403: запис видно, але дія не дозволена роллю.</summary>
    Forbidden,

    /// <summary>409: конфлікт версії чи стану.</summary>
    Conflict,

    /// <summary>503: зовнішнє джерело недоступне чи вичерпано його ліміт; варто повторити пізніше.</summary>
    Unavailable,

    /// <summary>429: перевищено ліміт, який рахує сам ендпоінт (а не загальний обмежувач запитів).</summary>
    TooManyRequests,

    /// <summary>410: ресурс був, але термін його дії минув.</summary>
    Gone,
}

/// <summary>Очікувана помилка застосунку з кодом для клієнта (<c>error_code</c>).</summary>
public sealed class AppException(
    ErrorKind kind,
    string errorCode,
    string? detail = null,
    IDictionary<string, string[]>? errors = null,
    IReadOnlyDictionary<string, object?>? extensions = null) : Exception(detail ?? errorCode)
{
    public ErrorKind Kind { get; } = kind;

    /// <summary>Стабільний машинний код, наприклад <c>task_not_found</c>.</summary>
    public string ErrorCode { get; } = errorCode;

    /// <summary>Пояснення для клієнта (<c>detail</c>); необов'язкове.</summary>
    public string? Detail { get; } = detail;

    /// <summary>Помилки валідації за полями.</summary>
    public IDictionary<string, string[]>? Errors { get; } = errors;

    /// <summary>Додаткові поля відповіді, наприклад <c>blocked_until</c>.</summary>
    public IReadOnlyDictionary<string, object?>? Extensions { get; } = extensions;
}
