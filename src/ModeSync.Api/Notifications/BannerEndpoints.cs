using System.Text.Json;
using System.Text.Json.Nodes;
using ModeSync.Api.Stream;
using StackExchange.Redis;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Notifications;

public sealed record BannerResponse(Guid Id, BannerLevel Level, string Text, string? LinkUrl, bool Dismissible, DateTimeOffset EndsAt);

public sealed record BannerRequest(
    BannerLevel? Level, string? TextUk, string? TextEn, string? LinkUrl, BannerAudience? Audience, string? RegionCode,
    DateTimeOffset? StartsAt, DateTimeOffset? EndsAt, bool? Dismissible, bool? AlsoNotify, string? Reason = null);

/// <summary>Системні банери: <c>GET /me/banners</c> — активні для мене й цього пристрою, закриття; адмін — створення й керування.</summary>
public static class BannerEndpoints
{
    /// <summary>Порядок показу: спершу важливіші.</summary>
    private static readonly BannerLevel[] Severity = [BannerLevel.Error, BannerLevel.Warning, BannerLevel.Info, BannerLevel.Success];

    public static void MapBannerEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/me/banners").WithTags("Notifications");
        group.MapGet("", Mine);
        group.MapPost("/{id:guid}/dismiss", Dismiss);
    }

    public static void MapAdminBanners(this RouteGroupBuilder admin)
    {
        var group = admin.MapGroup("/banners").WithTags("Admin");
        group.MapGet("", async (ModeSyncDbContext db, CancellationToken ct) => await db.SystemBanners.AsNoTracking().OrderByDescending(b => b.StartsAt).ToListAsync(ct));
        group.MapPost("", Create);
        group.MapPatch("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
    }

    private static async Task<List<BannerResponse>> Mine(ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var userId = me.UserId!.Value;
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Language, u.SystemRole }).SingleAsync(ct);
        var client = await db.UserSessions.Where(s => s.Id == me.SessionId).Select(s => (ClientApp?)s.Client).SingleOrDefaultAsync(ct);
        var regions = await db.LocationMembers.Where(m => m.UserId == userId).Select(m => m.Location.RegionId).OfType<string>().ToListAsync(ct);
        var banners = await db.SystemBanners.AsNoTracking()
            .Where(b => b.StartsAt <= now && b.EndsAt > now && !db.SystemBannerDismissals.Any(d => d.BannerId == b.Id && d.UserId == userId))
            .ToListAsync(ct);
        return [.. banners.Where(b => Sees(b, user.SystemRole, client, regions)).OrderBy(b => Array.IndexOf(Severity, b.Level)).ThenByDescending(b => b.StartsAt)
            .Select(b => new BannerResponse(b.Id, b.Level, user.Language == Messages.English ? b.TextEn : b.TextUk, b.LinkUrl, b.Dismissible, b.EndsAt))];
    }

    public static bool Sees(SystemBanner b, SystemRole role, ClientApp? client, IReadOnlyCollection<string> regions) => b.Audience switch
    {
        BannerAudience.Admins => role == SystemRole.Admin,
        BannerAudience.Region => b.RegionCode is { } r && regions.Contains(r),
        BannerAudience.Web => client == ClientApp.Web,
        BannerAudience.Mobile => client is ClientApp.Android or ClientApp.Ios,
        _ => true,
    };

    private static async Task<IResult> Dismiss(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var banner = await db.SystemBanners.SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "banner_not_found");
        if (!banner.Dismissible)
        {
            throw new AppException(ErrorKind.Conflict, "banner_not_dismissible");
        }

        var userId = me.UserId!.Value;
        if (!await db.SystemBannerDismissals.AnyAsync(d => d.BannerId == id && d.UserId == userId, ct))
        {
            db.SystemBannerDismissals.Add(new SystemBannerDismissal { BannerId = id, UserId = userId, DismissedAt = time.GetUtcNow() });
            await db.SaveChangesAsync(ct);
        }

        return Results.NoContent();
    }

    private static async Task<SystemBanner> Create(BannerRequest r, ModeSyncDbContext db, CurrentUser me, IAuditLog audit, TimeProvider time, IConnectionMultiplexer redis, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var banner = new SystemBanner { TextUk = "", TextEn = "", StartsAt = now, CreatedBy = me.UserId!.Value, CreatedAt = now };
        Apply(banner, r, creating: true);
        db.SystemBanners.Add(banner);
        audit.Record("banner.create", null, banner, r.Reason, targetRef: banner.Id.ToString());
        await db.SaveChangesAsync(ct);
        await ChangedAsync(redis, banner);
        if (banner.AlsoNotify && banner.StartsAt <= now)
        {
            await NotifyAsync(db, banner, now, ct);
        }

        return banner;
    }

    private static async Task<SystemBanner> Update(Guid id, BannerRequest r, ModeSyncDbContext db, IAuditLog audit, IConnectionMultiplexer redis, CancellationToken ct)
    {
        var banner = await db.SystemBanners.SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "banner_not_found");
        var before = new { banner.Level, banner.TextUk, banner.TextEn, banner.LinkUrl, banner.Audience, banner.RegionCode, banner.StartsAt, banner.EndsAt, banner.Dismissible };
        Apply(banner, r, creating: false);
        audit.Record("banner.update", before, banner, r.Reason, targetRef: id.ToString());
        await db.SaveChangesAsync(ct);
        await ChangedAsync(redis, banner);
        return banner;
    }

    private static async Task<IResult> Delete(Guid id, string? reason, ModeSyncDbContext db, IAuditLog audit, IConnectionMultiplexer redis, CancellationToken ct)
    {
        var banner = await db.SystemBanners.SingleOrDefaultAsync(b => b.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "banner_not_found");
        db.SystemBanners.Remove(banner);
        audit.Record("banner.delete", banner, null, reason, targetRef: id.ToString());
        await db.SaveChangesAsync(ct);
        await ChangedAsync(redis, banner);
        return Results.NoContent();
    }

    /// <summary>
    /// Подія <c>banners</c> у SSE всім підключеним: клієнт перечитує <c>GET /me/banners</c> без перезапуску.
    /// Банер на майбутнє клієнт покаже сам у <c>starts_at</c> з цієї ж події.
    /// </summary>
    private static Task<long> ChangedAsync(IConnectionMultiplexer redis, SystemBanner b) => redis.GetSubscriber().PublishAsync(
        ChangeMessage.Channel(null),
        JsonSerializer.Serialize(
            new ChangeMessage(0, StreamConnection.BannersType, "banner", b.Id, null, 0, null, false, null, new JsonObject { ["id"] = b.Id, ["starts_at"] = b.StartsAt, ["ends_at"] = b.EndsAt }, DateTimeOffset.UtcNow),
            ChangeJournalInterceptor.Json));

    private static void Apply(SystemBanner b, BannerRequest r, bool creating)
    {
        static string Text(string? value, string field) =>
            value?.Trim() is { Length: > 0 and <= SystemBanner.TextMaxLength } t ? t : throw LocationAccess.Invalid(field, "required");
        b.Level = r.Level ?? b.Level;
        b.TextUk = r.TextUk is not null || creating ? Text(r.TextUk, "text_uk") : b.TextUk;
        b.TextEn = r.TextEn is not null || creating ? Text(r.TextEn, "text_en") : b.TextEn;
        b.LinkUrl = r.LinkUrl is null ? b.LinkUrl
            : r.LinkUrl.Length == 0 ? null
            : Uri.TryCreate(r.LinkUrl, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? r.LinkUrl : throw LocationAccess.Invalid("link_url", "invalid");
        b.Audience = r.Audience ?? b.Audience;
        b.RegionCode = r.RegionCode ?? b.RegionCode;
        b.StartsAt = r.StartsAt ?? b.StartsAt;
        b.EndsAt = r.EndsAt ?? (creating ? throw LocationAccess.Invalid("ends_at", "required") : b.EndsAt);
        b.Dismissible = r.Dismissible ?? b.Dismissible;
        b.AlsoNotify = r.AlsoNotify ?? b.AlsoNotify;
        if (b.EndsAt <= b.StartsAt)
        {
            throw LocationAccess.Invalid("ends_at", "after_starts_at");
        }

        if (b.Audience == BannerAudience.Region && string.IsNullOrWhiteSpace(b.RegionCode))
        {
            throw LocationAccess.Invalid("region_code", "required");
        }
    }

    /// <summary>
    /// «Також сповістити»: системне сповіщення аудиторії. Для WEB / MOBILE — усім активним (пристрій тут не відомий).
    /// </summary>
    private static async Task NotifyAsync(ModeSyncDbContext db, SystemBanner b, DateTimeOffset now, CancellationToken ct)
    {
        var users = db.Users.Where(u => u.Status == UserStatus.Active);
        users = b.Audience switch
        {
            BannerAudience.Admins => users.Where(u => u.SystemRole == SystemRole.Admin),
            BannerAudience.Region => users.Where(u => db.LocationMembers.Any(m => m.UserId == u.Id && m.Location.RegionId == b.RegionCode)),
            _ => users,
        };
        // ponytail: одна пачка на всіх; для десятків тисяч користувачів — фонова задача з пакетами.
        foreach (var language in (string[])[Messages.Ukrainian, Messages.English])
        {
            var ids = await users.Where(u => u.Language == language).Select(u => u.Id).ToListAsync(ct);
            var text = language == Messages.English ? b.TextEn : b.TextUk;
            await Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.SystemAnnouncement, text, TargetType: "banner", TargetId: b.Id), ids.Select(id => new Recipient(id)), now, ct);
        }
    }
}
