using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Infrastructure.Notifications;

/// <summary>Лист зі сповіщення мовою користувача: вступ для типу (<c>email.intro.{тип}</c>), заголовок, текст.</summary>
public static class EmailTemplates
{
    public static string IntroKey(string typeKey) => $"email.intro.{typeKey}";

    public static EmailMessage Render(string to, string typeKey, string language, string title, string? body, string? unsubscribeUrl = null)
    {
        var intro = Messages.Text(IntroKey(typeKey), language) is var text && text != IntroKey(typeKey) ? text : Messages.Text("email.intro.default", language);
        var footer = Messages.Text("email.footer", language);
        var unsubscribe = Messages.Text("email.unsubscribe", language);
        static string e(string value) => WebUtility.HtmlEncode(value);
        var html = $"""
            <!DOCTYPE html><html lang="{e(language)}"><body style="font-family:sans-serif;color:#111">
            <p style="color:#555">{e(intro)}</p><h2>{e(title)}</h2>{(body is null ? "" : $"<p>{e(body).Replace("\n", "<br>", StringComparison.Ordinal)}</p>")}
            <hr><p style="color:#888;font-size:12px">{e(footer)}{(unsubscribeUrl is null ? "" : $" <a href=\"{e(unsubscribeUrl)}\">{e(unsubscribe)}</a>")}</p></body></html>
            """;
        var link = unsubscribeUrl is null ? "" : $"\n{unsubscribe}: {unsubscribeUrl}";
        return new(to, title, html, $"{intro}\n\n{title}\n{body}\n\n--\n{footer}{link}", unsubscribeUrl);
    }
}

/// <summary>
/// Надсилає доставки <c>PENDING</c>: in-app — подією SSE на свій пристрій, push — через FCM на токени пристрою
/// (недійсні видаляються), email — листом. Тимчасові збої повторюються з наростаючою паузою, після
/// <see cref="MaxAttempts"/> спроб доставка — <c>FAILED</c> (видно в статистиці доставки).
/// </summary>
public static class DeliverySender
{
    public const int MaxAttempts = 5;

    /// <summary>Скільки доставка «зайнята» вузлом, що її надсилає; якщо він упав — інший візьме її після цього.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    public static async Task<int> RunAsync(ModeSyncDbContext db, IPushSender push, IEmailSender email, IConnectionMultiplexer redis, DateTimeOffset now, CancellationToken ct, Func<Guid, string, string>? unsubscribeUrl = null)
    {
        var due = await db.NotificationDeliveries.AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.Pending && (d.ScheduledFor == null || d.ScheduledFor <= now)).OrderBy(d => d.Id).Take(500).ToListAsync(ct);
        var ids = due.Select(d => d.NotificationId).Distinct().ToList();
        var notifications = await db.Notifications.AsNoTracking().Where(n => ids.Contains(n.Id)).ToDictionaryAsync(n => n.Id, ct);
        var types = await db.NotificationTypes.AsNoTracking().ToDictionaryAsync(t => t.Key, ct);
        var userIds = due.Select(d => d.UserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new { u.Email, u.Language }, ct);
        var global = await db.NotificationGlobalSettings.AsNoTracking().SingleOrDefaultAsync(ct) ?? new NotificationGlobalSettings();
        var templates = await db.NotificationTemplates.AsNoTracking().ToDictionaryAsync(t => (t.TypeKey, t.Channel, t.Language), ct);
        var sent = 0;
        foreach (var d in due)
        {
            var claimed = await db.NotificationDeliveries.Where(x => x.Id == d.Id && x.Status == DeliveryStatus.Pending && x.Attempts == d.Attempts)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Attempts, d.Attempts + 1).SetProperty(x => x.ScheduledFor, now + Lease), ct);
            if (claimed == 0 || !notifications.TryGetValue(d.NotificationId, out var n) || !users.TryGetValue(d.UserId, out var user))
            {
                continue;
            }

            var type = types[n.TypeKey];
            var (title, body) = (d.Title ?? n.Title, d.Title is null ? n.Body : d.Body);
            if (templates.TryGetValue((n.TypeKey, d.Channel, user.Language), out var template))
            {
                (title, body) = NotificationTemplate.Render(template.TitleTemplate, template.BodyTemplate, title, body);
            }

            (DeliveryStatus Status, string? Error) result;
            try
            {
                result = d.Channel switch
                {
                    _ when global.DisabledChannels.Contains(d.Channel) => (DeliveryStatus.Skipped, "channel_disabled"),
                    NotificationChannels.Push when !type.IsAlert && global.MaxPushPerUserPerHour is { } max && await db.NotificationDeliveries.CountAsync(
                        x => x.UserId == d.UserId && x.Channel == NotificationChannels.Push && x.Status == DeliveryStatus.Sent && x.SentAt > now.AddHours(-1), ct) >= max
                        => (DeliveryStatus.Skipped, "rate_limited"),
                    NotificationChannels.InApp => await InAppAsync(redis, d, n, title, body),
                    NotificationChannels.Push => await PushAsync(db, push, d, n, type, title, body, ct),
                    _ when !email.Configured => (DeliveryStatus.Skipped, "email_not_configured"),
                    _ => await EmailAsync(email, EmailTemplates.Render(user.Email, n.TypeKey, user.Language, title, body, unsubscribeUrl?.Invoke(d.UserId, n.TypeKey)), ct),
                };
            }
            catch (Exception e) when (e is HttpRequestException or System.Net.Mail.SmtpException or RedisException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                result = (DeliveryStatus.Pending, e.GetType().Name + ": " + e.Message[..Math.Min(e.Message.Length, 300)]);
            }

            var retry = result.Status == DeliveryStatus.Pending;
            var failed = retry && d.Attempts + 1 >= MaxAttempts;
            await db.NotificationDeliveries.Where(x => x.Id == d.Id).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, failed ? DeliveryStatus.Failed : result.Status)
                .SetProperty(x => x.Error, result.Error)
                .SetProperty(x => x.SentAt, result.Status == DeliveryStatus.Sent ? now : null)
                .SetProperty(x => x.ScheduledFor, retry && !failed ? now.AddMinutes(Math.Pow(2, d.Attempts + 1)) : d.ScheduledFor), ct);
            sent += result.Status == DeliveryStatus.Sent ? 1 : 0;
        }

        return sent;
    }

    private static async Task<(DeliveryStatus, string?)> InAppAsync(IConnectionMultiplexer redis, NotificationDelivery d, Notification n, string title, string? body)
    {
        var payload = new JsonObject
        {
            ["id"] = n.Id, ["type_key"] = n.TypeKey, ["title"] = title, ["body"] = body, ["target_type"] = n.TargetType, ["target_id"] = n.TargetId, ["location_id"] = n.LocationId,
        };
        var message = new ChangeMessage(0, "notification", "notification", n.Id, null, 0, null, false, d.UserId, payload, n.CreatedAt, d.SessionId);
        await redis.GetSubscriber().PublishAsync(ChangeMessage.Channel(null), JsonSerializer.Serialize(message, ChangeJournalInterceptor.Json));
        return (DeliveryStatus.Sent, null);
    }

    private static async Task<(DeliveryStatus, string?)> PushAsync(
        ModeSyncDbContext db, IPushSender push, NotificationDelivery d, Notification n, NotificationType type, string title, string? body, CancellationToken ct)
    {
        var tokens = await db.DeviceTokens.AsNoTracking().Where(t => t.SessionId == d.SessionId).ToListAsync(ct);
        if (tokens.Count == 0)
        {
            return (DeliveryStatus.Skipped, "no_token");
        }

        var data = new Dictionary<string, string> { ["notification_id"] = n.Id.ToString(), ["type_key"] = n.TypeKey };
        if (n.TargetType is { } targetType && n.TargetId is { } targetId)
        {
            (data["target_type"], data["target_id"]) = (targetType, targetId.ToString());
        }

        var results = new List<(PushResult Result, string? Error)>();
        foreach (var token in tokens)
        {
            var urgent = type.IsAlert || type.Key == "power.off_soon";
            var r = await push.SendAsync(new PushMessage(token.Token, token.Platform, title, body, data, urgent, token.Sound, token.Vibrate), ct);
            if (r.Result == PushResult.InvalidToken)
            {
                await db.DeviceTokens.Where(t => t.Id == token.Id).ExecuteDeleteAsync(ct);
            }

            results.Add(r);
        }

        return results.Any(r => r.Result == PushResult.Sent) ? (DeliveryStatus.Sent, null)
            : results.Any(r => r.Result == PushResult.Retry) ? (DeliveryStatus.Pending, results.First(r => r.Result == PushResult.Retry).Error)
            : results.All(r => r.Result == PushResult.NotConfigured) ? (DeliveryStatus.Skipped, "push_not_configured")
            : (DeliveryStatus.Failed, results.Select(r => r.Error).FirstOrDefault(e => e is not null));
    }

    private static async Task<(DeliveryStatus, string?)> EmailAsync(IEmailSender email, EmailMessage message, CancellationToken ct)
    {
        await email.SendAsync(message, ct);
        return (DeliveryStatus.Sent, null);
    }
}
