using System.Net;
using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Notifications;

/// <summary>
/// Відписка з листа без входу (RFC 8058). GET показує сторінку з кнопкою (сканери посилань не відписують людину),
/// POST вимикає email для цього типу; поштові клієнти надсилають POST самі за заголовком List-Unsubscribe-Post.
/// </summary>
public static class UnsubscribeEndpoints
{
    public static void MapUnsubscribeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/unsubscribe/{token}", Page).AllowAnonymous().ExcludeFromDescription();
        app.MapPost("/unsubscribe/{token}", Unsubscribe).AllowAnonymous().DisableAntiforgery().WithTags("Notifications");
    }

    private static async Task<IResult> Page(string token, ModeSyncDbContext db, IConfiguration config, CancellationToken ct)
    {
        var (user, type, language) = await ReadAsync(token, db, config, ct);
        if (user is null)
        {
            return Html(language, Messages.Text("unsubscribe.invalid", language), null);
        }

        return Html(language, Messages.Text("unsubscribe.title", language) + $" · {type}", Messages.Text("unsubscribe.button", language));
    }

    /// <summary>Вимикає email для типу сповіщення з токена; повертає сторінку з результатом.</summary>
    private static async Task<IResult> Unsubscribe(string token, ModeSyncDbContext db, IConfiguration config, CancellationToken ct)
    {
        var (userId, typeKey, language) = await ReadAsync(token, db, config, ct);
        var type = userId is null ? null : await db.NotificationTypes.AsNoTracking().SingleOrDefaultAsync(t => t.Key == typeKey, ct);
        var pref = type is null
            ? null
            : await db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == userId && p.LocationId == null && p.TypeKey == typeKey && p.Group == null, ct);
        if (type is null || type.Policy == NotificationPolicy.Mandatory || pref?.LockedByAdmin == true)
        {
            return Html(language, Messages.Text("unsubscribe.invalid", language), null, StatusCodes.Status400BadRequest);
        }

        if (pref is null)
        {
            var group = await db.NotificationPreferences.AsNoTracking()
                .SingleOrDefaultAsync(p => p.UserId == userId && p.LocationId == null && p.TypeKey == null && p.Group == type.Group, ct);
            pref = new NotificationPreference { UserId = userId!.Value, TypeKey = typeKey, Channels = group?.Channels };
            db.NotificationPreferences.Add(pref);
        }

        pref.Channels = (pref.Channels ?? type.DefaultChannels).Where(c => c != NotificationChannels.Email).ToList();
        await db.SaveChangesAsync(ct);
        return Html(language, Messages.Text("unsubscribe.done", language, typeKey), null);
    }

    private static async Task<(Guid? User, string Type, string Language)> ReadAsync(string token, ModeSyncDbContext db, IConfiguration config, CancellationToken ct)
    {
        if (config["Auth:Jwt:SigningKey"] is not { Length: > 0 } secret || !UnsubscribeToken.TryRead(secret, token, out var userId, out var type))
        {
            return (null, "", "uk");
        }

        var language = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Language).SingleOrDefaultAsync(ct);
        return language is null ? (null, "", "uk") : (userId, type, language);
    }

    private static IResult Html(string language, string text, string? button, int status = StatusCodes.Status200OK)
    {
        static string e(string value) => WebUtility.HtmlEncode(value);
        var form = button is null ? "" : $"""<form method="post"><button type="submit" style="font-size:16px;padding:8px 16px">{e(button)}</button></form>""";
        return Results.Content(
            $"""<!DOCTYPE html><html lang="{e(language)}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>ModeSync</title></head><body style="font-family:sans-serif;max-width:480px;margin:48px auto;padding:0 16px"><h1 style="font-size:20px">ModeSync</h1><p>{e(text)}</p>{form}</body></html>""",
            "text/html; charset=utf-8",
            statusCode: status);
    }
}
