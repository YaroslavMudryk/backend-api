using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Notifications;

/// <param name="Sound"><c>loud</c> — гучна тривога з обходом «Не турбувати» (якщо пристрій дозволяє) або <c>system</c>.</param>
public sealed record PushTokenRequest(DevicePlatform Platform, string? Token, string? Sound = null, bool? Vibrate = null);

public sealed record DeliveryStat(string Channel, DeliveryStatus Status, int Count);

public sealed record DeliveryError(string Channel, string Error, int Count);

public sealed record DeliveryStats(DateTimeOffset Since, IReadOnlyList<DeliveryStat> ByStatus, IReadOnlyList<DeliveryError> TopErrors);

/// <summary>Токен FCM пристрою, тестовий push і статистика доставки для адміна.</summary>
public static partial class NotificationEndpoints
{
    public const int TestPushesPerHour = 3;

    private static void MapDeviceEndpoints(RouteGroupBuilder group)
    {
        group.MapPut("/me/sessions/{session}/push-token", SetPushToken);
        group.MapDelete("/me/sessions/{session}/push-token", DeletePushToken);
        group.MapPost("/me/sessions/{session}/test-push", TestPush);
    }

    /// <summary>Токен прив'язується до пристрою (сесії); той самий токен з іншої сесії переходить сюди.</summary>
    private static async Task<IResult> SetPushToken(string session, PushTokenRequest r, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var s = await SessionAsync(db, me, session, ct);
        var value = r.Token is { Length: > 0 and <= DeviceToken.TokenMaxLength } t ? t : throw LocationAccess.Invalid("token", "required");
        var token = await db.DeviceTokens.SingleOrDefaultAsync(x => x.Token == value, ct);
        if (token is null)
        {
            token = new DeviceToken { Token = value };
            db.DeviceTokens.Add(token);
        }

        (token.UserId, token.SessionId, token.Platform, token.LastSeenAt) = (s.UserId, s.Id, r.Platform, time.GetUtcNow());
        token.Sound = r.Sound is null ? token.Sound : r.Sound is "loud" or "system" ? r.Sound : throw LocationAccess.Invalid("sound", "loud_or_system");
        token.Vibrate = r.Vibrate ?? token.Vibrate;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeletePushToken(string session, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var s = await SessionAsync(db, me, session, ct);
        await db.DeviceTokens.Where(t => t.SessionId == s.Id).ExecuteDeleteAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Тестове сповіщення лише на цей пристрій, не частіше ніж <see cref="TestPushesPerHour"/> на годину.</summary>
    private static async Task<IResult> TestPush(string session, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var s = await SessionAsync(db, me, session, ct);
        var now = time.GetUtcNow();
        if (await db.Notifications.CountAsync(n => n.UserId == s.UserId && n.TypeKey == NotificationCatalog.TestPush && n.CreatedAt > now.AddHours(-1), ct) >= TestPushesPerHour)
        {
            throw new AppException(ErrorKind.TooManyRequests, "test_push_limit");
        }

        var language = await db.Users.Where(u => u.Id == s.UserId).Select(u => u.Language).SingleAsync(ct);
        var notification = new Notification { UserId = s.UserId, TypeKey = NotificationCatalog.TestPush, Title = Messages.Text("notify.test_push", language), CreatedAt = now };
        db.Notifications.Add(notification);
        foreach (var channel in (string[])[NotificationChannels.Push, NotificationChannels.InApp])
        {
            db.NotificationDeliveries.Add(new NotificationDelivery { NotificationId = notification.Id, UserId = s.UserId, SessionId = s.Id, Channel = channel, Status = DeliveryStatus.Pending });
        }

        await db.SaveChangesAsync(ct);
        return Results.Accepted($"/notifications/{notification.Id}");
    }

    /// <summary>Доставки за каналом і статусом і найчастіші помилки за останні <c>days</c> днів.</summary>
    private static async Task<DeliveryStats> Stats(int? days, ModeSyncDbContext db, TimeProvider time, CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-Math.Clamp(days ?? 7, 1, 90));
        var recent = db.NotificationDeliveries.Join(db.Notifications.Where(n => n.CreatedAt >= since), d => d.NotificationId, n => n.Id, (d, n) => d);
        var byStatus = await recent.GroupBy(d => new { d.Channel, d.Status }).Select(g => new DeliveryStat(g.Key.Channel, g.Key.Status, g.Count())).ToListAsync(ct);
        var errors = await recent.Where(d => d.Status == DeliveryStatus.Failed && d.Error != null).GroupBy(d => new { d.Channel, d.Error })
            .Select(g => new DeliveryError(g.Key.Channel, g.Key.Error!, g.Count())).OrderByDescending(e => e.Count).Take(10).ToListAsync(ct);
        return new(since, [.. byStatus.OrderBy(s => s.Channel).ThenBy(s => s.Status)], errors);
    }
}
