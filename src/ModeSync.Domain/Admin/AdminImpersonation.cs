namespace ModeSync.Domain.Admin;

/// <summary>Сесія «Перегляд як користувач»: лише читання, до 60 хв, користувача не повідомляємо.</summary>
public class AdminImpersonation
{
    public const int MaxMinutes = 60;
    public const int DefaultMinutes = 30;

    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid AdminId { get; set; }

    public Guid TargetUserId { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>Шаблони маршрутів, які відкривав адмін (<c>GET /locations/{id}/tasks</c>), без повторів.</summary>
    public List<string> ViewedSections { get; set; } = [];

    public bool IsActive(DateTimeOffset now) => EndedAt is null && ExpiresAt > now;
}
