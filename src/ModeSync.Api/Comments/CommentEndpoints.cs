using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Domain;
using ModeSync.Domain.Comments;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Comments;

/// <summary>Лише текст: поле вкладень є, щоб явно відхилити спробу прикріпити файл.</summary>
public sealed record CommentRequest(string? Body, JsonElement? Attachments = null);

public sealed record ReactionSummary(ReactionEmoji Emoji, int Count, bool Mine, IReadOnlyList<Guid> Users);

public sealed record CommentResponse(
    Guid Id, CommentTarget TargetType, Guid TargetId, Guid AuthorId, string Body, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, bool CanEdit,
    IReadOnlyList<ReactionSummary> Reactions, long Version);

/// <summary>
/// Коментарі й реакції до оголошень, голосувань і справ (реакції — ще й до коментарів). Видимість наслідує об'єкт;
/// пишуть від Учасника. Свій коментар можна змінити 15 хв, видалити — автор або Редактор. Реакції push не надсилають.
/// </summary>
public static class CommentEndpoints
{
    private static readonly Dictionary<string, (CommentTarget Comment, ReactionTarget Reaction)> Routes = new()
    {
        ["announcements"] = (CommentTarget.Announcement, ReactionTarget.Announcement),
        ["polls"] = (CommentTarget.Poll, ReactionTarget.Poll),
        ["tasks"] = (CommentTarget.Task, ReactionTarget.Task),
    };

    public static void MapCommentEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Comments");
        foreach (var (route, (comment, reaction)) in Routes)
        {
            group.MapGet($"/{route}/{{id:guid}}/comments", (Guid id, string? order, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
                List(comment, id, order, db, me, time, ct));
            group.MapPost($"/{route}/{{id:guid}}/comments", (Guid id, CommentRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
                Create(comment, id, request, db, me, time, ct)).RequireRateLimiting("comments");
            group.MapGet($"/{route}/{{id:guid}}/reactions", (Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
                Reactions(reaction, id, db, me, ct));
            group.MapPost($"/{route}/{{id:guid}}/reactions/{{emoji}}", (Guid id, string emoji, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
                Toggle(reaction, id, emoji, db, me, time, ct)).RequireRateLimiting("reactions");
        }

        group.MapPatch("/comments/{id:guid}", Edit).RequireRateLimiting("comments");
        group.MapDelete("/comments/{id:guid}", Delete);
        group.MapGet("/comments/{id:guid}/reactions", (Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
            Reactions(ReactionTarget.Comment, id, db, me, ct));
        group.MapPost("/comments/{id:guid}/reactions/{emoji}", (Guid id, string emoji, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            Toggle(ReactionTarget.Comment, id, emoji, db, me, time, ct)).RequireRateLimiting("reactions");
    }

    /// <summary>Порядок — з параметра <c>order</c> або з профілю (<c>comment_sort</c>).</summary>
    private static async Task<List<CommentResponse>> List(CommentTarget target, Guid id, string? order, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        await TargetAsync(db, me, (ReactionTarget)target, id, LocationRole.Viewer, ct);
        var sort = LocationAccess.Code<CommentSort>(order, "order")
            ?? await db.Users.Where(u => u.Id == me.UserId).Select(u => u.CommentSort).SingleAsync(ct);
        var query = db.Comments.AsNoTracking().Where(c => c.TargetType == target && c.TargetId == id);
        var comments = await (sort == CommentSort.NewestFirst ? query.OrderByDescending(c => c.CreatedAt) : query.OrderBy(c => c.CreatedAt)).ToListAsync(ct);
        var ids = comments.Select(c => c.Id).ToList();
        var reactions = await db.Reactions.AsNoTracking().Where(r => r.TargetType == ReactionTarget.Comment && ids.Contains(r.TargetId)).ToListAsync(ct);
        var now = time.GetUtcNow();
        return [.. comments.Select(c => From(c, reactions.Where(r => r.TargetId == c.Id), me.UserId!.Value, now))];
    }

    private static async Task<IResult> Create(CommentTarget target, Guid id, CommentRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var location = await TargetAsync(db, me, (ReactionTarget)target, id, LocationRole.Member, ct);
        var comment = new Comment { LocationId = location, TargetType = target, TargetId = id, AuthorId = me.UserId!.Value, Body = Body(request) };
        db.Comments.Add(comment);
        await db.SaveChangesAsync(ct);
        await SocialNotifications.CommentAsync(db, comment, time.GetUtcNow(), ct);
        return Results.Created($"/comments/{comment.Id}", From(comment, [], me.UserId!.Value, time.GetUtcNow()));
    }

    private static async Task<CommentResponse> Edit(Guid id, CommentRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var comment = await LoadAsync(db, me, id, ct);
        var now = time.GetUtcNow();
        if (comment.AuthorId != me.UserId)
        {
            throw new AppException(ErrorKind.Forbidden, "comment_author_only");
        }

        if (now - comment.CreatedAt > Comment.EditWindow)
        {
            throw new AppException(ErrorKind.Conflict, "comment_edit_window_passed");
        }

        (comment.Body, comment.EditedAt) = (Body(request), now);
        await db.SaveChangesAsync(ct);
        var reactions = await db.Reactions.AsNoTracking().Where(r => r.TargetType == ReactionTarget.Comment && r.TargetId == id).ToListAsync(ct);
        return From(comment, reactions, me.UserId!.Value, now);
    }

    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var comment = await LoadAsync(db, me, id, ct);
        if (comment.AuthorId != me.UserId)
        {
            await LocationAccess.RequireAsync(db, me, comment.LocationId, LocationRole.Editor, ct);
        }

        db.Comments.Remove(comment);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<List<ReactionSummary>> Reactions(ReactionTarget target, Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await TargetAsync(db, me, target, id, LocationRole.Viewer, ct);
        return Summary(await db.Reactions.AsNoTracking().Where(r => r.TargetType == target && r.TargetId == id).ToListAsync(ct), me.UserId!.Value);
    }

    /// <summary>Той самий запит ставить реакцію, якщо її немає, і знімає, якщо є.</summary>
    private static async Task<List<ReactionSummary>> Toggle(ReactionTarget target, Guid id, string emoji, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var kind = LocationAccess.Code<ReactionEmoji>(emoji, "emoji")!.Value;
        var location = await TargetAsync(db, me, target, id, LocationRole.Member, ct);
        var userId = me.UserId!.Value;
        var existing = await db.Reactions.SingleOrDefaultAsync(r => r.TargetType == target && r.TargetId == id && r.UserId == userId && r.Emoji == kind, ct);
        if (existing is null)
        {
            db.Reactions.Add(new Reaction { TargetType = target, TargetId = id, UserId = userId, Emoji = kind, LocationId = location, CreatedAt = time.GetUtcNow() });
        }
        else
        {
            db.Reactions.Remove(existing);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Подвійне натискання з двох пристроїв: стан уже такий, як треба.
            db.ChangeTracker.Clear();
        }

        return Summary(await db.Reactions.AsNoTracking().Where(r => r.TargetType == target && r.TargetId == id).ToListAsync(ct), userId);
    }

    /// <summary>
    /// Об'єкт існує, видимий мені й моя роль достатня; повертає локацію. Об'єкт лишається відстежуваним, щоб подія
    /// про реакцію чи коментар пішла від його імені (і з його видимістю).
    /// </summary>
    private static async Task<Guid> TargetAsync(ModeSyncDbContext db, CurrentUser me, ReactionTarget target, Guid id, LocationRole atLeast, CancellationToken ct)
    {
        Entity? entity = target switch
        {
            ReactionTarget.Task => (await TaskEndpoints.LoadAsync(db, me, id, LocationRole.Viewer, write: false, ct)).Task,
            ReactionTarget.Announcement => await db.Announcements.SingleOrDefaultAsync(a => a.Id == id, ct),
            ReactionTarget.Poll => await db.Polls.SingleOrDefaultAsync(p => p.Id == id, ct),
            _ => await LoadAsync(db, me, id, ct),
        };
        var location = entity switch
        {
            ILocationScoped scoped => scoped.LocationId,
            _ => throw new AppException(ErrorKind.NotFound, $"{target.ToString().ToLowerInvariant()}_not_found"),
        };
        await LocationAccess.RequireAsync(db, me, location, atLeast, ct);
        return location;
    }

    /// <summary>Коментар, видимий мені: до справи — лише якщо видно справу.</summary>
    private static async Task<Comment> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct)
    {
        var comment = await db.Comments.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "comment_not_found");
        if (comment.TargetType == CommentTarget.Task && !await db.Tasks.Where(TaskEndpoints.VisibleTo(me.UserId)).AnyAsync(t => t.Id == comment.TargetId, ct))
        {
            throw new AppException(ErrorKind.NotFound, "comment_not_found");
        }

        await LocationAccess.RequireAsync(db, me, comment.LocationId, LocationRole.Viewer, ct);
        return comment;
    }

    private static string Body(CommentRequest request)
    {
        if (request.Attachments is { ValueKind: not JsonValueKind.Null })
        {
            throw LocationAccess.Invalid("attachments", "text_only");
        }

        return LocationAccess.Name(request.Body, Comment.BodyMaxLength, "body");
    }

    private static List<ReactionSummary> Summary(IEnumerable<Reaction> reactions, Guid me) =>
        [.. reactions.GroupBy(r => r.Emoji).OrderBy(g => g.Key)
            .Select(g => new ReactionSummary(g.Key, g.Count(), g.Any(r => r.UserId == me), [.. g.OrderBy(r => r.CreatedAt).Select(r => r.UserId)]))];

    private static CommentResponse From(Comment c, IEnumerable<Reaction> reactions, Guid me, DateTimeOffset now) => new(
        c.Id, c.TargetType, c.TargetId, c.AuthorId, c.Body, c.CreatedAt, c.EditedAt, c.AuthorId == me && now - c.CreatedAt <= Comment.EditWindow,
        Summary(reactions, me), c.Version);
}
