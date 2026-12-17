namespace ModeSync.Domain.Notifications;

/// <summary>
/// Шаблон адміна для типу, каналу й мови. <c>{title}</c> і <c>{body}</c> — стандартний текст сповіщення,
/// тож шаблон може обгорнути його чи замінити. Застосовується під час надсилання.
/// </summary>
public class NotificationTemplate
{
    public required string TypeKey { get; set; }

    public required string Channel { get; set; }

    public required string Language { get; set; }

    public required string TitleTemplate { get; set; }

    public string? BodyTemplate { get; set; }

    public Guid UpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public static (string Title, string? Body) Render(string titleTemplate, string? bodyTemplate, string title, string? body)
    {
        string Fill(string t) => t.Replace("{title}", title, StringComparison.Ordinal).Replace("{body}", body ?? "", StringComparison.Ordinal).Trim();
        return (Fill(titleTemplate), bodyTemplate is null ? body : Fill(bodyTemplate) is { Length: > 0 } b ? b : null);
    }
}

/// <summary>Глобальні налаштування доставки (один рядок, <c>id = 1</c>).</summary>
public class NotificationGlobalSettings
{
    public int Id { get; set; } = 1;

    /// <summary>Канали, вимкнені для всіх: доставки пропускаються з <c>channel_disabled</c>.</summary>
    public List<string> DisabledChannels { get; set; } = [];

    /// <summary>Скільки push на годину отримує користувач; решта (крім тривог) — <c>rate_limited</c>. <c>null</c> — без ліміту.</summary>
    public int? MaxPushPerUserPerHour { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
