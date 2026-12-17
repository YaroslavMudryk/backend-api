using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Announcements;

public sealed record AnnouncementRequest(string? Title = null, string? Body = null, bool? IsPinned = null, bool? IsImportant = null, DateTimeOffset? ExpiresAt = null);

public sealed record AnnouncementResponse(
    Guid Id, Guid LocationId, Guid AuthorId, string? Title, string Body, bool IsPinned, bool IsImportant, DateTimeOffset? ExpiresAt,
    bool IsExpired, int ReadCount, int MemberCount, bool ReadByMe, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, long Version);

public sealed record AnnouncementReader(Guid UserId, DateTimeOffset? ReadAt);

public sealed record AnnouncementReadsResponse(IReadOnlyList<AnnouncementReader> Read, IReadOnlyList<AnnouncementReader> NotRead);

/// <summary>
/// Оголошення локації. Читають усі учасники; створюють від Учасника; своє редагує автор, закріплює й видаляє чуже — Редактор.
/// </summary>
public static class AnnouncementEndpoints
{
    public static void MapAnnouncementEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Announcements");
        group.MapGet("/locations/{id:guid}/announcements", List);
        group.MapPost("/locations/{id:guid}/announcements", Create);
        group.MapPatch("/announcements/{id:guid}", Update);
        group.MapDelete("/announcements/{id:guid}", Delete);
        group.MapPost("/announcements/{id:guid}/read", Read);
        group.MapGet("/announcements/{id:guid}/reads", Reads);
    }

    /// <summary>Закріплені вгорі, далі новіші; прострочені — лише з <c>include_expired</c>.</summary>
    private static async Task<List<AnnouncementResponse>> List(
        Guid id, bool? pinned, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "include_expired")] bool? includeExpired,
        ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        var now = time.GetUtcNow();
        var query = db.Announcements.Where(a => a.LocationId == id);
        if (includeExpired != true)
        {
            query = query.Where(a => a.ExpiresAt == null || a.ExpiresAt > now);
        }

        if (pinned is { } p)
        {
            query = query.Where(a => a.IsPinned == p);
        }

        var members = await db.LocationMembers.CountAsync(m => m.LocationId == id, ct);
        var rows = await query.OrderByDescending(a => a.IsPinned).ThenByDescending(a => a.CreatedAt)
            .Select(a => new { Announcement = a, ReadCount = a.Reads.Count, Mine = a.Reads.Any(r => r.UserId == me.UserId) })
            .ToListAsync(ct);
        return [.. rows.Select(r => From(r.Announcement, r.ReadCount, members, r.Mine, now))];
    }

    private static async Task<IResult> Create(Guid id, AnnouncementRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var member = await LocationAccess.RequireAsync(db, me, id, LocationRole.Member, ct);
        if (request.IsPinned == true && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        var announcement = new Announcement { LocationId = id, AuthorId = me.UserId!.Value, Body = "" };
        Apply(announcement, request, create: true, time.GetUtcNow());
        db.Announcements.Add(announcement);
        await db.SaveChangesAsync(ct);
        await SocialNotifications.AnnouncementAsync(db, announcement, time.GetUtcNow(), ct);
        var members = await db.LocationMembers.CountAsync(m => m.LocationId == id, ct);
        return Results.Created($"/announcements/{announcement.Id}", From(announcement, 0, members, false, time.GetUtcNow()));
    }

    /// <summary>Текст і термін — лише автор; закріплення — Редактор і вище.</summary>
    private static async Task<AnnouncementResponse> Update(Guid id, AnnouncementRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (announcement, member) = await LoadAsync(db, me, id, ct);
        var editsContent = request.Title is not null || request.Body is not null || request.IsImportant is not null || request.ExpiresAt is not null;
        if ((editsContent && announcement.AuthorId != me.UserId) || (request.IsPinned is not null && member.Role < LocationRole.Editor) || member.Role < LocationRole.Member)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        var wasImportant = announcement.IsImportant;
        Apply(announcement, request, create: false, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        if (!wasImportant && announcement.IsImportant)
        {
            await SocialNotifications.AnnouncementAsync(db, announcement, time.GetUtcNow(), ct);
        }

        return await ResponseAsync(db, me, announcement, time, ct);
    }

    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (announcement, member) = await LoadAsync(db, me, id, ct);
        if (!(announcement.AuthorId == me.UserId && member.Role >= LocationRole.Member) && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        db.Announcements.Remove(announcement);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Прочитання фіксується один раз: повторний виклик не змінює часу.</summary>
    private static async Task<AnnouncementResponse> Read(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (announcement, _) = await LoadAsync(db, me, id, ct);
        if (!await db.AnnouncementReads.AnyAsync(r => r.AnnouncementId == id && r.UserId == me.UserId, ct))
        {
            announcement.Reads.Add(new AnnouncementRead { AnnouncementId = id, UserId = me.UserId!.Value, ReadAt = time.GetUtcNow() });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Інший пристрій позначив одночасно — запис уже є.
                db.ChangeTracker.Clear();
            }
        }

        return await ResponseAsync(db, me, (await LoadAsync(db, me, id, ct)).Announcement, time, ct);
    }

    /// <summary>Хто прочитав і хто ні (поточні учасники локації).</summary>
    private static async Task<AnnouncementReadsResponse> Reads(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (announcement, _) = await LoadAsync(db, me, id, ct);
        var reads = await db.AnnouncementReads.Where(r => r.AnnouncementId == id).ToDictionaryAsync(r => r.UserId, r => r.ReadAt, ct);
        var members = await db.LocationMembers.Where(m => m.LocationId == announcement.LocationId).OrderBy(m => m.JoinedAt).Select(m => m.UserId).ToListAsync(ct);
        return new(
            [.. reads.OrderBy(r => r.Value).Select(r => new AnnouncementReader(r.Key, r.Value))],
            [.. members.Where(m => !reads.ContainsKey(m)).Select(m => new AnnouncementReader(m, null))]);
    }

    private static void Apply(Announcement a, AnnouncementRequest r, bool create, DateTimeOffset now)
    {
        if (create || r.Body is not null)
        {
            var body = LocationAccess.Name(r.Body, Announcement.BodyMaxLength, "body");
            a.Body = body;
        }

        if (r.Title is not null)
        {
            a.Title = LocationAccess.Optional(r.Title, Announcement.TitleMaxLength, "title");
        }

        if (r.ExpiresAt is { } expires)
        {
            a.ExpiresAt = expires > now ? expires : throw LocationAccess.Invalid("expires_at", "must_be_in_future");
        }

        a.IsPinned = r.IsPinned ?? a.IsPinned;
        a.IsImportant = r.IsImportant ?? a.IsImportant;
    }

    private static async Task<(Announcement Announcement, LocationMember Member)> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct)
    {
        var announcement = await db.Announcements.SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "announcement_not_found");
        return (announcement, await LocationAccess.RequireAsync(db, me, announcement.LocationId, LocationRole.Viewer, ct));
    }

    private static async Task<AnnouncementResponse> ResponseAsync(ModeSyncDbContext db, CurrentUser me, Announcement a, TimeProvider time, CancellationToken ct)
    {
        var reads = await db.AnnouncementReads.Where(r => r.AnnouncementId == a.Id).Select(r => r.UserId).ToListAsync(ct);
        var members = await db.LocationMembers.CountAsync(m => m.LocationId == a.LocationId, ct);
        return From(a, reads.Count, members, reads.Contains(me.UserId!.Value), time.GetUtcNow());
    }

    private static AnnouncementResponse From(Announcement a, int reads, int members, bool mine, DateTimeOffset now) => new(
        a.Id, a.LocationId, a.AuthorId, a.Title, a.Body, a.IsPinned, a.IsImportant, a.ExpiresAt, a.ExpiresAt <= now, reads, members, mine, a.CreatedAt, a.UpdatedAt, a.Version);
}
