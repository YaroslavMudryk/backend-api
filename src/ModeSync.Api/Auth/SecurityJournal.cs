using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.GeoIp;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Auth;

/// <summary>
/// Журнал безпеки акаунта. Дії самого користувача отримують IP, країну й місто запиту;
/// дії адміна й системи — ні (IP адміна користувачу не показуємо).
/// </summary>
public sealed class SecurityJournal(ModeSyncDbContext db, TimeProvider time, IHttpContextAccessor http, GeoIpLocator geo)
{
    private readonly List<SecurityEvent> toNotify = [];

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
        var e = db.SecurityEvents.Add(new SecurityEvent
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
        }).Entity;
        if (type == SecurityEventType.SignInNewDevice || actor == SecurityActor.Admin)
        {
            toNotify.Add(e);
        }
    }

    /// <summary>
    /// Після збереження: сповіщення безпеки про записане — вхід з нового пристрою (якщо <c>notify_new_sign_in</c>;
    /// з пристроєм, містом і дією «Вийти з нього»), блокування (лист із причиною й датою) і інші дії адміна з акаунтом.
    /// </summary>
    public async Task NotifyAsync(CancellationToken ct)
    {
        var events = toNotify.ToList();
        toNotify.Clear();
        foreach (var e in events)
        {
            var draft = e.Type switch
            {
                SecurityEventType.SignInNewDevice => await NewSignInAsync(e, ct),
                SecurityEventType.AccountBlocked => new NotificationDraft(
                    NotificationCatalog.AccountBlocked, "@notify.account_blocked",
                    BlockedUntil(e) is { } until ? "@notify.account_blocked_until" : "@notify.account_blocked_forever", Args: [e.Reason ?? "", BlockedUntil(e) ?? ""]),
                _ => new NotificationDraft(NotificationCatalog.AdminAction, "@notify.admin_action", $"@notify.admin.{e.Type}", Args: [e.Reason ?? ""]),
            };
            if (draft is not null)
            {
                await Notifier.PublishAsync(db, draft, [new(e.UserId)], e.CreatedAt, ct);
            }
        }
    }

    private async Task<NotificationDraft?> NewSignInAsync(SecurityEvent e, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == e.UserId && u.NotifyNewSignIn, ct))
        {
            return null;
        }

        var s = await db.UserSessions.AsNoTracking().SingleAsync(x => x.Id == e.SessionId, ct);
        var device = s.OsName is null ? s.DeviceName : $"{s.DeviceName} ({s.OsName})";
        var place = string.Join(", ", new[] { e.IpCity, e.IpCountry }.OfType<string>());
        return new NotificationDraft(
            NotificationCatalog.NewSignIn, "@notify.new_sign_in", place.Length == 0 ? "@notify.new_sign_in_body_no_city" : "@notify.new_sign_in_body",
            TargetType: "session", TargetId: s.Id, Args: [device, place]);
    }

    /// <summary>Дата «до» з деталей блокування, як <c>yyyy-MM-dd HH:mm UTC</c>.</summary>
    private static string? BlockedUntil(SecurityEvent e) =>
        e.Details is { } d && JsonElement.Parse(d).TryGetProperty("until", out var u) && u.ValueKind == JsonValueKind.String
            ? u.GetDateTimeOffset().ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture)
            : null;

    /// <summary>IP клієнта; за проксі його підставляє <c>ForwardedHeaders</c> лише від довірених проксі.</summary>
    public static IPAddress? RequestIp(HttpContext? context) =>
        context?.Connection.RemoteIpAddress is { } ip && ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : context?.Connection.RemoteIpAddress;
}
