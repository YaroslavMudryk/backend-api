using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Comments;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure.Notifications;

/// <summary>Сповіщення оголошень, голосувань і коментарів.</summary>
public static class SocialNotifications
{
    /// <summary><c>announcement.created</c> або <c>announcement.important</c> (проходить крізь тихі години) учасникам локації.</summary>
    public static async Task AnnouncementAsync(ModeSyncDbContext db, Announcement a, DateTimeOffset now, CancellationToken ct)
    {
        var type = a.IsImportant ? "announcement.important" : "announcement.created";
        var draft = new NotificationDraft(type, a.Title ?? Short(a.Body), await ModuleNotifications.NameAsync(db, a.AuthorId, ct), "announcement", a.Id, $"{type}:{a.Id}");
        await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, a.LocationId, ct), a.LocationId, a.AuthorId, now, ct);
    }

    /// <summary><c>poll.created</c> учасникам локації.</summary>
    public static async Task PollCreatedAsync(ModeSyncDbContext db, Poll poll, DateTimeOffset now, CancellationToken ct)
    {
        var draft = new NotificationDraft("poll.created", "@notify.poll_created", await ModuleNotifications.NameAsync(db, poll.AuthorId, ct), "poll", poll.Id, Args: [poll.Question]);
        await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, poll.LocationId, ct), poll.LocationId, poll.AuthorId, now, ct);
    }

    /// <summary><c>poll.result</c> учасникам локації, крім того, хто закрив вручну.</summary>
    public static async Task PollResultAsync(ModeSyncDbContext db, Poll poll, Guid? closedBy, DateTimeOffset now, CancellationToken ct)
    {
        var winner = poll.Options.FirstOrDefault(o => o.Id == poll.WinningOptionId)?.Text;
        var draft = new NotificationDraft("poll.result", "@notify.poll_result", winner, "poll", poll.Id, $"poll.result:{poll.Id}", Once: true, Args: [poll.Question]);
        await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, poll.LocationId, ct), poll.LocationId, closedBy, now, ct);
    }

    /// <summary><c>comment.created</c> автору запису, відповідальним (для справ) і тим, хто вже коментував; приватні справи — лише автору.</summary>
    public static async Task CommentAsync(ModeSyncDbContext db, Comment c, DateTimeOffset now, CancellationToken ct)
    {
        List<Guid> responsible = [];
        List<Guid> to;
        var privateTask = false;
        switch (c.TargetType)
        {
            case CommentTarget.Task:
                var task = await db.Tasks.Include(t => t.Assignees).SingleAsync(t => t.Id == c.TargetId, ct);
                responsible = task.AssigneeOrder != AssigneeOrder.Fixed ? (task.CurrentAssigneeId is { } cur ? [cur] : [])
                    : task.AssigneeMode == AssigneeMode.AllMembers ? await ModuleNotifications.MembersAsync(db, task.LocationId, ct)
                    : [.. task.Assignees.Select(a => a.UserId)];
                privateTask = task.Visibility == TaskVisibility.Private;
                to = privateTask ? [task.CreatedBy] : [task.CreatedBy, .. responsible];
                break;
            case CommentTarget.Announcement:
                to = [await db.Announcements.Where(a => a.Id == c.TargetId).Select(a => a.AuthorId).SingleAsync(ct)];
                break;
            default:
                to = [await db.Polls.Where(p => p.Id == c.TargetId).Select(p => p.AuthorId).SingleAsync(ct)];
                break;
        }

        if (!privateTask)
        {
            to.AddRange(await db.Comments.Where(x => x.TargetType == c.TargetType && x.TargetId == c.TargetId).Select(x => x.AuthorId).Distinct().ToListAsync(ct));
        }

        var target = c.TargetType switch { CommentTarget.Task => "task", CommentTarget.Announcement => "announcement", _ => "poll" };
        var draft = new NotificationDraft("comment.created", "@notify.comment_created", Short(c.Body), target, c.TargetId, $"comment.created:{c.TargetId}",
            Args: [await ModuleNotifications.NameAsync(db, c.AuthorId, ct) ?? ""]);
        await ModuleNotifications.SendAsync(db, draft, to, c.LocationId, c.AuthorId, now, ct, c.TargetType == CommentTarget.Task ? responsible : null);
    }

    private static string Short(string text) => text.Length <= 80 ? text : text[..79] + "…";
}
