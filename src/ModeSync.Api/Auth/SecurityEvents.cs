using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Users;

namespace ModeSync.Api.Auth;

public static class SecurityEvents
{
    /// <summary>Додає запис журналу безпеки в поточну одиницю роботи.</summary>
    public static void Record(
        this DbSet<SecurityEvent> events,
        DateTimeOffset at,
        Guid userId,
        SecurityEventType type,
        Guid? sessionId = null,
        object? details = null,
        SecurityActor actor = SecurityActor.User,
        Guid? actorId = null,
        string? reason = null) =>
        events.Add(new SecurityEvent
        {
            UserId = userId,
            Type = type,
            Actor = actor,
            ActorId = actor == SecurityActor.User ? userId : actorId,
            SessionId = sessionId,
            Details = details is null ? null : JsonSerializer.Serialize(details, JsonDefaults.Options),
            Reason = reason,
            CreatedAt = at,
        });
}
