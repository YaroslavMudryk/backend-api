using System.Net;
using System.Text.Json;
using ModeSync.Application;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.GeoIp;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Auth;

/// <summary>
/// Журнал безпеки акаунта. Дії самого користувача отримують IP, країну й місто запиту;
/// дії адміна й системи — ні (IP адміна користувачу не показуємо).
/// </summary>
public sealed class SecurityJournal(ModeSyncDbContext db, TimeProvider time, IHttpContextAccessor http, GeoIpLocator geo)
{
    /// <summary>Додає запис у поточну одиницю роботи; зберігається разом зі зміною.</summary>
    public void Record(
        Guid userId,
        SecurityEventType type,
        Guid? sessionId = null,
        object? details = null,
        SecurityActor actor = SecurityActor.User,
        Guid? actorId = null,
        string? reason = null)
    {
        var ip = actor == SecurityActor.User ? RequestIp(http.HttpContext) : null;
        var location = geo.Locate(ip);
        db.SecurityEvents.Add(new SecurityEvent
        {
            UserId = userId,
            Type = type,
            Actor = actor,
            ActorId = actor == SecurityActor.User ? userId : actorId,
            SessionId = sessionId,
            Ip = ip,
            IpCountry = location.Country,
            IpCity = location.City,
            Details = details is null ? null : JsonSerializer.Serialize(details, JsonDefaults.Options),
            Reason = reason,
            CreatedAt = time.GetUtcNow(),
        });
    }

    /// <summary>IP клієнта; за проксі його підставляє <c>ForwardedHeaders</c> лише від довірених проксі.</summary>
    public static IPAddress? RequestIp(HttpContext? context) =>
        context?.Connection.RemoteIpAddress is { } ip && ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : context?.Connection.RemoteIpAddress;
}
