using ModeSync.Domain.Notifications;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Tasks;

/// <summary>Сповіщення справ: призначення, черга, виконання іншим, (прострочення — <c>TaskOverdueJob</c>).</summary>
public static class TaskNotifications
{
    /// <summary>Хто відповідає зараз: у черзі чи барабані — поточний, інакше всі призначені.</summary>
    public static async Task<List<Guid>> ResponsibleAsync(ModeSyncDbContext db, TaskItem task, CancellationToken ct) =>
        task.AssigneeOrder != AssigneeOrder.Fixed ? (task.CurrentAssigneeId is { } c ? [c] : []) : await Assignments.EligibleAsync(db, task, ct);

    /// <summary><c>task.assigned</c> новим відповідальним (кого не було в <paramref name="before"/>).</summary>
    public static async Task AssignedAsync(ModeSyncDbContext db, TaskItem task, IReadOnlyCollection<Guid> before, Guid? actor, DateTimeOffset now, CancellationToken ct)
    {
        var eligible = await Assignments.EligibleAsync(db, task, ct);
        await SendAsync(db, "task.assigned", task, eligible.Except(before), actor, eligible, now, ct);
    }

    /// <summary><c>task.my_turn</c> тому, до кого перейшла черга або кого обрав барабан.</summary>
    public static Task MyTurnAsync(ModeSyncDbContext db, TaskItem task, Guid? actor, DateTimeOffset now, CancellationToken ct) =>
        task.CurrentAssigneeId is { } c ? SendAsync(db, "task.my_turn", task, [c], actor, null, now, ct, dedup: $"task.my_turn:{task.Id}:{c}") : Task.CompletedTask;

    /// <summary><c>task.completed_by_other</c> автору й відповідальним.</summary>
    public static async Task CompletedAsync(ModeSyncDbContext db, TaskItem task, IReadOnlyCollection<Guid> eligible, Guid? actor, DateTimeOffset now, CancellationToken ct) =>
        await SendAsync(db, "task.completed_by_other", task, task.Visibility == TaskVisibility.Private ? [task.CreatedBy] : [task.CreatedBy, .. eligible], actor, eligible, now, ct);

    private static async Task SendAsync(
        ModeSyncDbContext db, string type, TaskItem task, IEnumerable<Guid> to, Guid? actor, IReadOnlyCollection<Guid>? responsible, DateTimeOffset now, CancellationToken ct, string? dedup = null)
    {
        var draft = new NotificationDraft(type, "@notify." + type.Replace('.', '_'), await ModuleNotifications.NameAsync(db, actor, ct), "task", task.Id, dedup, Args: [task.Title]);
        await ModuleNotifications.SendAsync(db, draft, to, task.LocationId, actor, now, ct, responsible);
    }
}
