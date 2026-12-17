using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Tasks;

/// <param name="RotateAssignees">Скорочення для <c>assignee_order = ROTATE</c>.</param>
public sealed record AssignRequest(
    AssigneeMode? AssigneeMode = null,
    IReadOnlyList<Guid>? UserIds = null,
    CompletionRule? CompletionRule = null,
    AssigneeOrder? AssigneeOrder = null,
    bool? RotateAssignees = null);

/// <param name="Candidates">Учасники й ваги на момент крутіння: імена для анімації та перевірка чесності.</param>
public sealed record DrawResponse(
    Guid Id,
    DateOnly OccurrenceDate,
    int AttemptNo,
    Guid ResultUserId,
    Guid? SpunBy,
    DateTimeOffset SpunAt,
    IReadOnlyList<DrawCandidate> Candidates,
    DrawStatus Status,
    Guid? ConfirmedBy,
    DateTimeOffset? ConfirmedAt);

/// <param name="Wins">Скільки разів людину обрано й підтверджено.</param>
public sealed record DrawStat(Guid UserId, int Wins, int Spins);

public sealed record DrawHistoryResponse(IReadOnlyList<DrawResponse> Spins, IReadOnlyList<DrawStat> Stats);

/// <summary>
/// Відповідальні й «Циганський барабан». Результат крутіння обирає сервер криптостійким генератором і записує до того,
/// як клієнт покаже анімацію, тож на всіх пристроях він однаковий.
/// </summary>
public static class Assignments
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static void MapAssignmentEndpoints(this RouteGroupBuilder api)
    {
        var tasks = api.MapGroup("/tasks/{id:guid}").WithTags("Task assignees");
        tasks.MapPatch("/assign", Assign);
        tasks.MapPost("/draw", Draw).RequireRateLimiting("task_draw");
        tasks.MapPost("/draw/{spinId:guid}/confirm", Confirm);
        tasks.MapGet("/draws", History);
    }

    /// <summary>Хто відповідає, у порядку черги: вибрані учасники або всі, хто може виконувати справи (від <c>MEMBER</c>).</summary>
    public static async Task<List<Guid>> EligibleAsync(ModeSyncDbContext db, TaskItem task, CancellationToken ct) => task.AssigneeMode switch
    {
        AssigneeMode.Users => task.Assignees.OrderBy(a => a.RotationOrder).Select(a => a.UserId).ToList(),
        AssigneeMode.AllMembers => (await db.LocationMembers.Where(m => m.LocationId == task.LocationId).ToListAsync(ct))
            .Where(m => m.Role >= LocationRole.Member).OrderBy(m => m.JoinedAt).Select(m => m.UserId).ToList(),
        _ => [],
    };

    public static async Task<TaskDrawSpin> SpinAsync(
        ModeSyncDbContext db, TaskItem task, Location location, Guid? spunBy, DrawStatus status, TimeProvider time, CancellationToken ct, Guid? justCompleted = null)
    {
        var eligible = await EligibleAsync(db, task, ct);
        if (eligible.Count == 0)
        {
            throw new AppException(ErrorKind.Conflict, "no_assignees");
        }

        var now = time.GetUtcNow();
        var recent = await db.TaskActivities.Where(a => a.TaskId == task.Id && a.Action == TaskAction.Completed && a.UserId != null)
            .OrderByDescending(a => a.CreatedAt).Take(Assignment.FairnessWindow).Select(a => a.UserId!.Value).ToListAsync(ct);
        if (justCompleted is { } done)
        {
            recent.Insert(0, done);
        }

        var spins = await db.TaskDrawSpins.Where(s => s.TaskId == task.Id).OrderByDescending(s => s.SpunAt).ThenByDescending(s => s.AttemptNo).ToListAsync(ct);
        var candidates = Assignment.DrawCandidates(eligible, recent, spins.FirstOrDefault()?.ResultUserId);
        var occurrence = LocalTime.DateOf(task.DueAt ?? now, LocalTime.Zone(location.TimeZone));
        foreach (var pending in spins.Where(s => s.Status == DrawStatus.Pending))
        {
            pending.Status = DrawStatus.Respun;
        }

        var spin = db.TaskDrawSpins.Add(new TaskDrawSpin
        {
            TaskId = task.Id,
            OccurrenceDate = occurrence,
            AttemptNo = spins.Count(s => s.OccurrenceDate == occurrence) + 1,
            ResultUserId = Assignment.Pick(candidates, RandomNumberGenerator.GetInt32),
            SpunBy = spunBy,
            SpunAt = now,
            Candidates = JsonSerializer.Serialize(candidates, Json),
            Status = status,
            ConfirmedAt = status == DrawStatus.Confirmed ? now : null,
        }).Entity;
        task.CurrentAssigneeId = spin.ResultUserId;
        return spin;
    }

    private static async Task<TaskResponse> Assign(Guid id, AssignRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, member) = await TaskEndpoints.LoadAsync(db, me, id, LocationRole.Editor, write: true, ct);
        var before = await EligibleAsync(db, task, ct);
        var mode = request.AssigneeMode ?? task.AssigneeMode;
        var order = request.AssigneeOrder
            ?? (request.RotateAssignees == true ? AssigneeOrder.Rotate : request.RotateAssignees == false && task.AssigneeOrder == AssigneeOrder.Rotate ? AssigneeOrder.Fixed : task.AssigneeOrder);
        if (mode == AssigneeMode.None)
        {
            order = AssigneeOrder.Fixed;
        }

        if (mode == AssigneeMode.Users)
        {
            var ids = request.UserIds?.Distinct().ToList() ?? task.Assignees.OrderBy(a => a.RotationOrder).Select(a => a.UserId).ToList();
            if (ids.Count == 0)
            {
                throw LocationAccess.Invalid("user_ids", "required");
            }

            var roles = await db.LocationMembers.Where(m => m.LocationId == task.LocationId && ids.Contains(m.UserId)).ToDictionaryAsync(m => m.UserId, m => m.Role, ct);
            if (ids.Any(u => !roles.TryGetValue(u, out var role) || role < LocationRole.Member))
            {
                throw LocationAccess.Invalid("user_ids", "must_be_members_who_can_complete");
            }

            if (task.Visibility == TaskVisibility.Private && ids.Any(u => u != task.CreatedBy))
            {
                throw LocationAccess.Invalid("user_ids", "private_task_cannot_be_assigned");
            }

            task.Assignees.RemoveAll(a => !ids.Contains(a.UserId));
            foreach (var (userId, index) in ids.Select((u, i) => (u, i)))
            {
                var row = task.Assignees.SingleOrDefault(a => a.UserId == userId);
                if (row is null)
                {
                    task.Assignees.Add(row = new TaskAssignee { TaskId = task.Id, UserId = userId });
                }

                row.RotationOrder = index;
            }
        }
        else
        {
            if (mode == AssigneeMode.AllMembers && task.Visibility == TaskVisibility.Private)
            {
                throw LocationAccess.Invalid("assignee_mode", "private_task_cannot_be_assigned");
            }

            task.Assignees.Clear();
        }

        (task.AssigneeMode, task.AssigneeOrder, task.RotateAssignees) = (mode, order, order == AssigneeOrder.Rotate);
        task.CompletionRule = request.CompletionRule ?? task.CompletionRule;
        var eligible = await EligibleAsync(db, task, ct);
        task.CurrentAssigneeId = order switch
        {
            AssigneeOrder.Rotate => task.CurrentAssigneeId is { } c && eligible.Contains(c) ? c : eligible.Count > 0 ? eligible[0] : null,
            AssigneeOrder.Random => task.CurrentAssigneeId is { } c && eligible.Contains(c) ? c : null,
            _ => null,
        };

        // Барабан крутиться одразу, а той, хто призначав, бачить анімацію й підтверджує результат.
        if (order == AssigneeOrder.Random && task.CurrentAssigneeId is null)
        {
            await SpinAsync(db, task, member.Location, me.UserId, DrawStatus.Pending, time, ct);
        }

        TaskEndpoints.Log(db, task, me, TaskAction.Assigned, time);
        await db.SaveChangesAsync(ct);
        await TaskNotifications.AssignedAsync(db, task, before, me.UserId, time.GetUtcNow(), ct);
        return TaskResponse.From(task, time.GetUtcNow());
    }

    /// <summary>«Крутнути ще»: автор справи й редактори. Попереднє непідтверджене крутіння стає «перекрученим».</summary>
    private static async Task<IResult> Draw(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, member) = await LoadForDrumAsync(db, me, id, ct);
        if (task.AssigneeOrder != AssigneeOrder.Random)
        {
            throw new AppException(ErrorKind.Conflict, "task_not_random");
        }

        var spin = await SpinAsync(db, task, member.Location, me.UserId, DrawStatus.Pending, time, ct);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/tasks/{id}/draws", Response(spin));
    }

    /// <summary>«Готово»: підтверджує останнє крутіння.</summary>
    private static async Task<DrawResponse> Confirm(Guid id, Guid spinId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, _) = await LoadForDrumAsync(db, me, id, ct);
        var spin = await db.TaskDrawSpins.SingleOrDefaultAsync(s => s.Id == spinId && s.TaskId == id && s.Status == DrawStatus.Pending, ct)
            ?? throw new AppException(ErrorKind.NotFound, "draw_not_found");
        (spin.Status, spin.ConfirmedBy, spin.ConfirmedAt) = (DrawStatus.Confirmed, me.UserId, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await TaskNotifications.MyTurnAsync(db, task, me.UserId, time.GetUtcNow(), ct);
        return Response(spin);
    }

    private static async Task<DrawHistoryResponse> History(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await TaskEndpoints.LoadAsync(db, me, id, LocationRole.Viewer, write: false, ct);
        var spins = await db.TaskDrawSpins.Where(s => s.TaskId == id).OrderByDescending(s => s.SpunAt).ThenByDescending(s => s.AttemptNo).ToListAsync(ct);
        var stats = spins.GroupBy(s => s.ResultUserId)
            .Select(g => new DrawStat(g.Key, g.Count(s => s.Status == DrawStatus.Confirmed), g.Count()))
            .OrderByDescending(s => s.Wins).ToList();
        return new DrawHistoryResponse(spins.Select(Response).ToList(), stats);
    }

    private static async Task<(TaskItem Task, LocationMember Member)> LoadForDrumAsync(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct)
    {
        var (task, member) = await TaskEndpoints.LoadAsync(db, me, id, LocationRole.Viewer, write: false, ct);
        return task.CreatedBy == me.UserId || member.Role >= LocationRole.Editor
            ? (task, member)
            : throw new AppException(ErrorKind.Forbidden, "location_role_required");
    }

    private static DrawResponse Response(TaskDrawSpin s) => new(
        s.Id, s.OccurrenceDate, s.AttemptNo, s.ResultUserId, s.SpunBy, s.SpunAt,
        JsonSerializer.Deserialize<List<DrawCandidate>>(s.Candidates, Json)!, s.Status, s.ConfirmedBy, s.ConfirmedAt);
}
