using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Tasks;

public enum DueFilter
{
    Overdue,
    Today,
    Tomorrow,
    Weekend,
    None,
}

/// <summary>
/// Справи. Бачать за видимістю (<c>PRIVATE</c> — лише автор); створюють і редагують від <c>EDITOR</c>
/// (свою приватну справу — від <c>MEMBER</c>); виконують від <c>MEMBER</c>. Дати рахуються в часовому поясі локації.
/// </summary>
public static class TaskEndpoints
{
    private static readonly TimeOnly EndOfDay = new(23, 59, 59);

    public static void MapTaskEndpoints(this RouteGroupBuilder api)
    {
        var tasks = api.MapGroup("/tasks").WithTags("Tasks");
        tasks.MapGet("/", List);
        tasks.MapGet("/today", Today);
        tasks.MapPost("/", Create);
        tasks.MapPost("/quick", Quick);
        tasks.MapGet("/{id:guid}", Get);
        tasks.MapPatch("/{id:guid}", Update);
        tasks.MapDelete("/{id:guid}", Delete);
        tasks.MapPatch("/{id:guid}/complete", Complete);
        tasks.MapPatch("/{id:guid}/uncomplete", Uncomplete);
        tasks.MapPatch("/{id:guid}/snooze", Snooze);
        tasks.MapPatch("/{id:guid}/zones/{zoneId:guid}/complete", CompleteZone);
        tasks.MapGet("/{id:guid}/activity", Activity);
        tasks.MapPost("/{id:guid}/steps", AddStep);
        tasks.MapPost("/{id:guid}/duplicate", Duplicate);
        api.MapPatch("/task-steps/{stepId:guid}", UpdateStep).WithTags("Tasks");
        api.MapDelete("/task-steps/{stepId:guid}", DeleteStep).WithTags("Tasks");
        api.MapGet("/locations/{locationId:guid}/places", Places).WithTags("Tasks");
    }

    /// <summary>Справи, які бачить користувач: приватні — лише автор, «я і відповідальні» — автор і відповідальні.</summary>
    public static Expression<Func<TaskItem, bool>> VisibleTo(Guid? userId) =>
        t => t.Visibility == TaskVisibility.Shared || t.CreatedBy == userId
            || (t.Visibility == TaskVisibility.Assignees && (t.AssigneeMode == AssigneeMode.AllMembers || t.Assignees.Any(a => a.UserId == userId)));

    /// <summary>
    /// Де я відповідальний: у черзі чи за барабаном — коли зараз моя черга, інакше — коли я серед відповідальних
    /// (зокрема через «усі учасники»).
    /// </summary>
    private static Expression<Func<TaskItem, bool>> AssignedTo(Guid? userId) =>
        t => t.AssigneeOrder != AssigneeOrder.Fixed
            ? t.CurrentAssigneeId == userId
            : t.AssigneeMode == AssigneeMode.AllMembers || (t.AssigneeMode == AssigneeMode.Users && t.Assignees.Any(a => a.UserId == userId));

    /// <summary>Справа потрапляє в кімнату: уся локація, своє місце, кімната серед зон справи або в її групі.</summary>
    private static Expression<Func<TaskItem, bool>> InZone(ModeSyncDbContext db, Guid zoneId) =>
        t => t.ZoneScope == ZoneScope.Location || t.ZoneScope == ZoneScope.CustomPlace
            || t.Zones.Any(z => z.ZoneId == zoneId)
            || (t.ZoneScope == ZoneScope.ZoneGroup && db.ZoneGroups.Any(g => g.Id == t.ZoneGroupId && (g.IncludesAll || g.Zones.Any(z => z.Id == zoneId))));

    private static async Task<List<TaskResponse>> List(
        ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct,
        [FromQuery(Name = "location_id")] Guid? locationId = null,
        [FromQuery(Name = "zone_id")] Guid? zoneId = null,
        string? type = null,
        string? visibility = null,
        string? status = null,
        string? due = null,
        [FromQuery(Name = "custom_place")] bool customPlace = false,
        [FromQuery(Name = "assigned_to")] string? assignedTo = null)
    {
        if (assignedTo is not (null or "me"))
        {
            throw LocationAccess.Invalid("assigned_to", "only_me");
        }

        var state = LocationAccess.Code<TaskState>(status, "status") ?? TaskState.Todo;
        var query = await QueryAsync(db, me, locationId, zoneId, ct);
        query = query.Where(t => t.Status == state);
        query = LocationAccess.Code<TaskType>(type, "type") is { } ty ? query.Where(t => t.Type == ty) : query;
        query = LocationAccess.Code<TaskVisibility>(visibility, "visibility") is { } v ? query.Where(t => t.Visibility == v) : query;
        var dueFilter = LocationAccess.Code<DueFilter>(due, "due");
        query = customPlace ? query.Where(t => t.ZoneScope == ZoneScope.CustomPlace) : query;
        query = assignedTo is null ? query : query.Where(AssignedTo(me.UserId));
        var found = await query.Include(t => t.Zones).Include(t => t.Steps).Include(t => t.Assignees).ToListAsync(ct);

        // ponytail: фільтр за терміном у пам'яті, бо «сьогодні» залежить від часового поясу кожної локації; справ у домівці — сотні.
        var now = time.GetUtcNow();
        var zones = await TimeZonesAsync(db, found, ct);
        return Sort(found.Where(t => dueFilter is not { } d || MatchesDue(t, d, LocalTime.Today(now, zones[t.LocationId]), zones[t.LocationId], now)), now);
    }

    /// <summary>«Мої справи на сьогодні»: невиконані з терміном до сьогодні включно або без терміну; прострочені — угорі.</summary>
    internal static async Task<List<TaskResponse>> Today(
        ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct,
        [FromQuery(Name = "location_id")] Guid? locationId = null,
        [FromQuery(Name = "zone_id")] Guid? zoneId = null)
    {
        var query = await QueryAsync(db, me, locationId, zoneId, ct);
        var found = await query.Where(t => t.Status == TaskState.Todo).Include(t => t.Zones).Include(t => t.Steps).Include(t => t.Assignees).ToListAsync(ct);
        var now = time.GetUtcNow();
        var zones = await TimeZonesAsync(db, found, ct);
        return Sort(found.Where(t =>
        {
            var today = LocalTime.Today(now, zones[t.LocationId]);
            return (t.DueStart is null || t.DueStart <= today) && (t.DueAt is null || LocalTime.DateOf(t.DueAt.Value, zones[t.LocationId]) <= today);
        }), now);
    }

    private static async Task<TaskResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, member) = await LoadAsync(db, me, id, LocationRole.Viewer, write: false, ct);
        var next = Array.Empty<DateOnly>() as IReadOnlyList<DateOnly>;
        if (task.Recurrence() is { } rec && task.ScheduleStart is { } start && task.DueAt is { } dueAt)
        {
            var dueDate = LocalTime.DateOf(dueAt, LocalTime.Zone(member.Location.TimeZone));
            next = [dueDate, .. rec.NextDates(start, dueDate, 4)];
        }

        return TaskResponse.From(task, time.GetUtcNow()) with { NextOccurrences = next };
    }

    private static async Task<IResult> Create(TaskRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var task = await CreateAsync(request, null, db, me, time, ct);
        return Results.Created($"/tasks/{task.Id}", TaskResponse.From(task, time.GetUtcNow()));
    }

    /// <summary>Копія справи з тими самими полями, кімнатами, кроками й відповідальними; кроки — невиконані.</summary>
    private static async Task<IResult> Duplicate(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (t, member) = await LoadAsync(db, me, id, LocationRole.Viewer, write: false, ct);
        var zone = LocalTime.Zone(member.Location.TimeZone);
        var copy = await CreateAsync(
            new TaskRequest(
                t.LocationId, t.Title, t.Description, t.Type, t.Visibility, t.ZoneScope, [.. t.Zones.Select(z => z.ZoneId)], t.ZoneGroupId, t.ScopeLabel, t.PlaceText,
                t.PerZoneCompletion, t.ScheduleType, t.ScheduleInterval, t.ScheduleWeekdays, t.ScheduleMonthDay, t.ScheduleMonthWeekday, t.ScheduleAnchor,
                t.RecurrenceRule, t.ScheduleUntil, t.DueAt is null ? DuePreset.None : DuePreset.Custom,
                t.DueAt is { } due ? LocalTime.DateOf(due, zone) : null,
                t is { DueHasTime: true, DueAt: { } at } ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime) : null,
                t.RequiresPower, t.AllowedDuringAlert, t.IsEmergencyAction, [.. t.Steps.OrderBy(s => s.SortOrder).Select(s => s.Title)]),
            null, db, me, time, ct);
        (copy.AssigneeMode, copy.CompletionRule, copy.AssigneeOrder, copy.RotateAssignees) = (t.AssigneeMode, t.CompletionRule, t.AssigneeOrder, t.RotateAssignees);
        copy.Assignees.AddRange(t.Assignees.Select(a => new TaskAssignee { TaskId = copy.Id, UserId = a.UserId, RotationOrder = a.RotationOrder }));
        copy.CurrentAssigneeId = t.CurrentAssigneeId;
        await db.SaveChangesAsync(ct);
        return Results.Created($"/tasks/{copy.Id}", TaskResponse.From(copy, time.GetUtcNow()));
    }

    /// <summary>Створення справи; <paramref name="id"/> — id з клієнта (офлайн-створення).</summary>
    internal static async Task<TaskItem> CreateAsync(TaskRequest request, Guid? id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        if (request.LocationId is not { } locationId)
        {
            throw LocationAccess.Invalid("location_id", "required");
        }

        var visibility = request.Visibility ?? TaskVisibility.Shared;
        var member = await LocationAccess.RequireAsync(db, me, locationId, visibility == TaskVisibility.Private ? LocationRole.Member : LocationRole.Editor, ct);
        var task = new TaskItem { LocationId = locationId, Title = "", CreatedBy = me.UserId!.Value };
        if (id is { } clientId)
        {
            task.Id = clientId;
        }

        await ApplyAsync(db, task, request with { Visibility = visibility }, member.Location, time.GetUtcNow(), create: true, ct);
        foreach (var (title, i) in (request.Steps ?? []).Select((s, i) => (s, i)))
        {
            task.Steps.Add(new TaskStep { Title = LocationAccess.Name(title, TaskItem.TitleMaxLength, "steps"), SortOrder = i });
        }

        db.Tasks.Add(task);
        Log(db, task, me, TaskAction.Created, time);
        await db.SaveChangesAsync(ct);
        return task;
    }

    private static async Task<IResult> Quick(QuickTaskRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var user = await db.Users.SingleAsync(u => u.Id == me.UserId, ct);
        var locationId = request.LocationId ?? user.ActiveLocationId ?? throw LocationAccess.Invalid("location_id", "required");
        var zoneId = request.LocationId is null || request.LocationId == user.ActiveLocationId ? user.ActiveZoneId : null;
        return await Create(
            new TaskRequest(
                LocationId: locationId,
                Title: request.Title,
                ZoneScope: zoneId is null ? ZoneScope.Location : ZoneScope.Zones,
                ZoneIds: zoneId is { } z ? [z] : null,
                DuePreset: request.DuePreset),
            db, me, time, ct);
    }

    internal static async Task<TaskResponse> Update(Guid id, TaskRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, member) = await LoadAsync(db, me, id, LocationRole.Editor, write: true, ct);
        if (request.Visibility == TaskVisibility.Private && task.CreatedBy != me.UserId)
        {
            throw LocationAccess.Invalid("visibility", "only_author_can_make_private");
        }

        await ApplyAsync(db, task, request with { LocationId = null, Steps = null }, member.Location, time.GetUtcNow(), create: false, ct);
        Log(db, task, me, TaskAction.Updated, time);
        await db.SaveChangesAsync(ct);
        return TaskResponse.From(task, time.GetUtcNow());
    }

    internal static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (task, _) = await LoadAsync(db, me, id, LocationRole.Editor, write: true, ct);
        db.Tasks.Remove(task);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Відмітка виконання. Повторювана справа переходить на наступну дату розкладу (за календарем — після пізнішої з дат
    /// терміну й виконання; від виконання — від сьогодні) і знову відкривається в той день.
    /// </summary>
    internal static async Task<TaskResponse> Complete(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, member) = await LoadAsync(db, me, id, LocationRole.Member, write: false, ct);
        if (task.Status == TaskState.Done)
        {
            throw new AppException(ErrorKind.Conflict, "task_already_done");
        }

        if (task.CompletionRule == CompletionRule.Each && task.AssigneeMode != AssigneeMode.None)
        {
            // Кожен окремо: відмічаю своє, справа закривається, коли відмітили всі.
            var eligible = await Assignments.EligibleAsync(db, task, ct);
            if (!eligible.Contains(me.UserId!.Value))
            {
                throw new AppException(ErrorKind.Forbidden, "not_assignee");
            }

            var mine = task.Assignees.SingleOrDefault(a => a.UserId == me.UserId);
            if (mine?.CompletedAt is not null)
            {
                throw new AppException(ErrorKind.Conflict, "task_already_done");
            }

            if (mine is null)
            {
                task.Assignees.Add(mine = new TaskAssignee { TaskId = task.Id, UserId = me.UserId.Value });
            }

            mine.CompletedAt = time.GetUtcNow();
            if (!eligible.All(id => task.Assignees.Any(a => a.UserId == id && a.CompletedAt is not null)))
            {
                Log(db, task, me, TaskAction.Completed, time, details: Details(task));
                await db.SaveChangesAsync(ct);
                return TaskResponse.From(task, time.GetUtcNow());
            }
        }

        var (turn, eligibleNow) = (task.CurrentAssigneeId, await Assignments.EligibleAsync(db, task, ct));
        await CompleteNowAsync(db, task, member.Location, me, time, ct);
        await db.SaveChangesAsync(ct);
        await TaskNotifications.CompletedAsync(db, task, eligibleNow, me.UserId, time.GetUtcNow(), ct);
        if (task.CurrentAssigneeId != turn)
        {
            await TaskNotifications.MyTurnAsync(db, task, me.UserId, time.GetUtcNow(), ct);
        }

        return TaskResponse.From(task, time.GetUtcNow());
    }

    /// <summary>Скасування відмітки: повертає термін, який був до неї. Працює, поки справа не відкрилася знову.</summary>
    private static async Task<TaskResponse> Uncomplete(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, _) = await LoadAsync(db, me, id, LocationRole.Member, write: false, ct);
        var mine = task.CompletionRule == CompletionRule.Each ? task.Assignees.SingleOrDefault(a => a.UserId == me.UserId && a.CompletedAt is not null) : null;
        if (task.Status != TaskState.Done && mine is null)
        {
            throw new AppException(ErrorKind.Conflict, "task_not_done");
        }

        if (mine is not null)
        {
            mine.CompletedAt = null;
        }

        var details = await db.TaskActivities.Where(a => a.TaskId == id && a.Action == TaskAction.Completed)
            .OrderByDescending(a => a.CreatedAt).Select(a => a.Details).FirstOrDefaultAsync(ct);
        Guid? previousAssignee = null;
        if (details is not null && task.Status == TaskState.Done)
        {
            var previous = JsonSerializer.Deserialize<CompletedDetails>(details, JsonSerializerOptions.Web)!;
            (task.DueAt, task.ScheduleStart, previousAssignee) = (previous.DueAt, previous.ScheduleStart, previous.CurrentAssigneeId);
        }

        (task.Status, task.ReopensAt, task.CompletedAt, task.CompletedBy) = (TaskState.Todo, null, null, null);
        task.CurrentAssigneeId = previousAssignee ?? task.CurrentAssigneeId;
        Log(db, task, me, TaskAction.Reopened, time);
        await db.SaveChangesAsync(ct);
        return TaskResponse.From(task, time.GetUtcNow());
    }

    /// <summary>Відкласти: переносить термін на <c>until</c> (наприклад, на завтра); справа зникає з «Сьогодні» до нового терміну.</summary>
    private static async Task<TaskResponse> Snooze(Guid id, SnoozeTaskRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, _) = await LoadAsync(db, me, id, LocationRole.Member, write: false, ct);
        var now = time.GetUtcNow();
        if (request.Until is not { } until || until <= now)
        {
            throw LocationAccess.Invalid("until", "must_be_in_future");
        }

        if (task.Status == TaskState.Done)
        {
            throw new AppException(ErrorKind.Conflict, "task_already_done");
        }

        var details = JsonSerializer.Serialize(new { from = task.DueAt, until }, JsonSerializerOptions.Web);
        (task.DueAt, task.DueStart, task.DuePreset) = (until, null, DuePreset.Custom);
        Log(db, task, me, TaskAction.Snoozed, time, details: details);
        await db.SaveChangesAsync(ct);
        return TaskResponse.From(task, now);
    }

    /// <summary>Виконання в одній кімнаті; коли відмічено всі — справа виконана.</summary>
    private static async Task<TaskResponse> CompleteZone(Guid id, Guid zoneId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (task, member) = await LoadAsync(db, me, id, LocationRole.Member, write: false, ct);
        var zone = task.Zones.SingleOrDefault(z => z.ZoneId == zoneId);
        if (!task.PerZoneCompletion || zone is null)
        {
            throw new AppException(ErrorKind.NotFound, "zone_not_in_task");
        }

        if (task.Status == TaskState.Done || zone.CompletedAt is not null)
        {
            throw new AppException(ErrorKind.Conflict, "task_already_done");
        }

        (zone.CompletedAt, zone.CompletedBy) = (time.GetUtcNow(), me.UserId);
        Log(db, task, me, TaskAction.ZoneCompleted, time, zoneId);
        if (task.Zones.All(z => z.CompletedAt is not null))
        {
            await CompleteNowAsync(db, task, member.Location, me, time, ct);
        }

        await db.SaveChangesAsync(ct);
        return TaskResponse.From(task, time.GetUtcNow());
    }

    private static async Task<List<TaskActivityResponse>> Activity(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LoadAsync(db, me, id, LocationRole.Viewer, write: false, ct);
        return await db.TaskActivities.Where(a => a.TaskId == id).OrderByDescending(a => a.CreatedAt).Take(200)
            .Select(a => new TaskActivityResponse(a.Id, a.Action, a.UserId, a.ZoneId, a.OccurrenceDate, a.CreatedAt))
            .ToListAsync(ct);
    }

    private static async Task<IResult> AddStep(Guid id, StepRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (task, _) = await LoadAsync(db, me, id, LocationRole.Editor, write: true, ct);
        var step = new TaskStep
        {
            TaskId = task.Id,
            Title = LocationAccess.Name(request.Title, TaskItem.TitleMaxLength, "title"),
            SortOrder = request.SortOrder ?? (task.Steps.Count == 0 ? 0 : task.Steps.Max(s => s.SortOrder) + 1),
        };
        db.TaskSteps.Add(step);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/task-steps/{step.Id}", new StepResponse(step.Id, step.Title, step.SortOrder, step.IsDone));
    }

    /// <summary>Відмітити підпункт може кожен, хто виконує справи; назву й порядок змінює той, хто редагує справу.</summary>
    private static async Task<StepResponse> UpdateStep(Guid stepId, StepRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var step = await db.TaskSteps.SingleOrDefaultAsync(s => s.Id == stepId, ct) ?? throw new AppException(ErrorKind.NotFound, "task_not_found");
        var edit = request.Title is not null || request.SortOrder is not null;
        await LoadAsync(db, me, step.TaskId, edit ? LocationRole.Editor : LocationRole.Member, write: edit, ct);
        step.Title = request.Title is null ? step.Title : LocationAccess.Name(request.Title, TaskItem.TitleMaxLength, "title");
        step.SortOrder = request.SortOrder ?? step.SortOrder;
        step.IsDone = request.IsDone ?? step.IsDone;
        await db.SaveChangesAsync(ct);
        return new StepResponse(step.Id, step.Title, step.SortOrder, step.IsDone);
    }

    private static async Task<IResult> DeleteStep(Guid stepId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var step = await db.TaskSteps.SingleOrDefaultAsync(s => s.Id == stepId, ct) ?? throw new AppException(ErrorKind.NotFound, "task_not_found");
        await LoadAsync(db, me, step.TaskId, LocationRole.Editor, write: true, ct);
        db.TaskSteps.Remove(step);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Підказки для «Свого місця»: раніше використані тексти локації, найсвіжіші першими.</summary>
    private static async Task<List<string>> Places(Guid locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, locationId, LocationRole.Viewer, ct);
        var places = await db.Tasks.Where(VisibleTo(me.UserId))
            .Where(t => t.LocationId == locationId && t.ZoneScope == ZoneScope.CustomPlace && t.PlaceText != null)
            .OrderByDescending(t => t.CreatedAt).Select(t => t.PlaceText!).Take(100).ToListAsync(ct);
        return places.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    private static async Task CompleteNowAsync(ModeSyncDbContext db, TaskItem task, Location location, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var zone = LocalTime.Zone(location.TimeZone);
        var today = LocalTime.Today(now, zone);
        var dueDate = task.DueAt is { } d ? LocalTime.DateOf(d, zone) : today;
        var details = Details(task);
        Log(db, task, me, TaskAction.Completed, time, occurrence: dueDate, details: details);

        if (task.Recurrence() is { } rec)
        {
            var calendar = task.ScheduleAnchor == ScheduleAnchor.Calendar;
            var start = calendar ? task.ScheduleStart ?? dueDate : today;
            if (rec.Next(start, calendar ? (dueDate > today ? dueDate : today) : today) is { } next)
            {
                var timeOfDay = task.DueHasTime && task.DueAt is { } at ? LocalTime.TimeOf(at, zone) : EndOfDay;
                (task.ScheduleStart, task.DueAt) = (start, LocalTime.ToUtc(next, timeOfDay, zone));
                task.ReopensAt = LocalTime.ToUtc(next, TimeOnly.MinValue, zone);

                // Наступний повтор — наступному в черзі або тому, кого обере барабан.
                if (task.AssigneeOrder == AssigneeOrder.Rotate)
                {
                    task.CurrentAssigneeId = Assignment.NextInRotation(await Assignments.EligibleAsync(db, task, ct), task.CurrentAssigneeId);
                }
                else if (task.AssigneeOrder == AssigneeOrder.Random && task.AssigneeMode != AssigneeMode.None)
                {
                    await Assignments.SpinAsync(db, task, location, spunBy: null, DrawStatus.Confirmed, time, ct, justCompleted: me.UserId);
                }
            }
        }

        (task.Status, task.CompletedAt, task.CompletedBy) = (TaskState.Done, now, me.UserId);
    }

    private static string Details(TaskItem task) =>
        JsonSerializer.Serialize(new CompletedDetails(task.DueAt, task.ScheduleStart, task.CurrentAssigneeId), JsonSerializerOptions.Web);

    private static async Task ApplyAsync(ModeSyncDbContext db, TaskItem task, TaskRequest r, Location location, DateTimeOffset now, bool create, CancellationToken ct)
    {
        if (r.Title is not null || create)
        {
            task.Title = LocationAccess.Name(r.Title, TaskItem.TitleMaxLength, "title");
        }

        if (r.Description is not null)
        {
            task.Description = LocationAccess.Optional(r.Description, 2000, "description");
        }

        task.Visibility = r.Visibility ?? task.Visibility;
        task.RequiresPower = r.RequiresPower ?? task.RequiresPower;
        task.AllowedDuringAlert = r.AllowedDuringAlert ?? task.AllowedDuringAlert;
        task.IsEmergencyAction = r.IsEmergencyAction ?? task.IsEmergencyAction;

        if (create || r.ZoneScope is not null || r.ZoneIds is not null || r.ZoneGroupId is not null || r.PlaceText is not null || r.ScopeLabel is not null)
        {
            await ApplyScopeAsync(db, task, r, ct);
        }

        task.PerZoneCompletion = task.ZoneScope == ZoneScope.Zones && (r.PerZoneCompletion ?? task.PerZoneCompletion);

        var scheduleChanged = create || r.Type is not null || r.ScheduleType is not null || r.ScheduleInterval is not null || r.ScheduleWeekdays is not null
            || r.ScheduleMonthDay is not null || r.ScheduleMonthWeekday is not null || r.ScheduleAnchor is not null || r.RecurrenceRule is not null
            || r.ScheduleUntil is not null;
        if (scheduleChanged)
        {
            ApplySchedule(task, r);
        }

        if (scheduleChanged || r.DuePreset is not null || r.DueDate is not null || r.DueTime is not null)
        {
            ApplyDue(task, r, LocalTime.Zone(location.TimeZone), now);
        }
    }

    private static async Task ApplyScopeAsync(ModeSyncDbContext db, TaskItem task, TaskRequest r, CancellationToken ct)
    {
        var scope = r.ZoneScope ?? (r.PlaceText is not null ? ZoneScope.CustomPlace : r.ZoneIds is not null ? ZoneScope.Zones
            : r.ZoneGroupId is not null ? ZoneScope.ZoneGroup : task.ZoneScope);
        (task.ZoneScope, task.ZoneGroupId, task.PlaceText, task.ScopeLabel) = (scope, null, null, null);
        var zoneIds = new HashSet<Guid>();
        switch (scope)
        {
            case ZoneScope.Location:
                task.ScopeLabel = r.ScopeLabel is null ? null : LocationAccess.Optional(r.ScopeLabel, 40, "scope_label");
                break;
            case ZoneScope.Zones:
                zoneIds = [.. r.ZoneIds ?? task.Zones.Select(z => z.ZoneId)];
                if (zoneIds.Count == 0)
                {
                    throw LocationAccess.Invalid("zone_ids", "required");
                }

                if (await db.Zones.CountAsync(z => z.LocationId == task.LocationId && zoneIds.Contains(z.Id), ct) != zoneIds.Count)
                {
                    throw LocationAccess.Invalid("zone_ids", "zone_not_in_location");
                }

                break;
            case ZoneScope.ZoneGroup:
                task.ZoneGroupId = r.ZoneGroupId is { } groupId && await db.ZoneGroups.AnyAsync(g => g.Id == groupId && g.LocationId == task.LocationId, ct)
                    ? groupId
                    : throw LocationAccess.Invalid("zone_group_id", r.ZoneGroupId is null ? "required" : "zone_group_not_in_location");
                break;
            default:
                task.PlaceText = LocationAccess.Name(r.PlaceText, TaskItem.PlaceTextMaxLength, "place_text");
                break;
        }

        task.Zones.RemoveAll(z => !zoneIds.Contains(z.ZoneId));
        task.Zones.AddRange(zoneIds.Where(id => task.Zones.All(z => z.ZoneId != id)).Select(id => new TaskZone { TaskId = task.Id, ZoneId = id }));
    }

    private static void ApplySchedule(TaskItem task, TaskRequest r)
    {
        task.Type = r.Type ?? task.Type;
        if (task.Type == TaskType.OneOff)
        {
            (task.ScheduleType, task.ScheduleInterval, task.ScheduleWeekdays, task.ScheduleMonthDay, task.ScheduleMonthWeekday) = (null, 1, null, null, null);
            (task.ScheduleAnchor, task.RecurrenceRule, task.ScheduleStart, task.ScheduleUntil) = (ScheduleAnchor.Calendar, null, null, null);
            return;
        }

        task.ScheduleType = r.ScheduleType ?? task.ScheduleType ?? throw LocationAccess.Invalid("schedule_type", "required");
        task.ScheduleInterval = r.ScheduleInterval ?? task.ScheduleInterval;
        task.ScheduleWeekdays = r.ScheduleWeekdays?.Select(d => d.ToUpperInvariant()).ToList() ?? task.ScheduleWeekdays;
        task.ScheduleMonthDay = r.ScheduleMonthDay ?? task.ScheduleMonthDay;
        task.ScheduleMonthWeekday = r.ScheduleMonthWeekday?.ToUpperInvariant() ?? task.ScheduleMonthWeekday;
        task.ScheduleAnchor = r.ScheduleAnchor ?? task.ScheduleAnchor;
        task.ScheduleUntil = r.ScheduleUntil ?? task.ScheduleUntil;
        var rule = task.ScheduleType == ScheduleType.Custom ? r.RecurrenceRule ?? task.RecurrenceRule : null;
        var rec = Recurrence.From(task.ScheduleType.Value, task.ScheduleInterval, task.ScheduleWeekdays, task.ScheduleMonthDay,
            task.ScheduleMonthWeekday, rule, task.ScheduleUntil, out var error);
        if (rec is null)
        {
            var parts = error!.Split(':', 2);
            throw LocationAccess.Invalid(parts[0], parts[1]);
        }

        task.RecurrenceRule = rec.ToRRule();
    }

    /// <summary>
    /// Термін за пресетом у часовому поясі локації; без часу — кінець дня. «На вихідних» — вікно з найближчої суботи
    /// (або сьогодні, якщо вже вихідні) до неділі. Для повторюваної справи — перша дата розкладу, не раніша за термін.
    /// </summary>
    private static void ApplyDue(TaskItem task, TaskRequest r, TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = LocalTime.Today(now, zone);
        var preset = r.DuePreset ?? task.DuePreset;
        var keep = r.DuePreset is null && task.DueAt is { } existing ? LocalTime.DateOf(existing, zone) : (DateOnly?)null;
        TimeOnly? timeOfDay = r.DueTime ?? (r.DuePreset is null && task.DueHasTime && task.DueAt is { } at ? LocalTime.TimeOf(at, zone) : null);
        var weekendStart = today.DayOfWeek == DayOfWeek.Sunday ? today : today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7);
        DateOnly? start = preset == DuePreset.Weekend ? weekendStart : null;
        DateOnly? date = preset switch
        {
            DuePreset.None => null,
            DuePreset.Today => today,
            DuePreset.Tomorrow => today.AddDays(1),
            DuePreset.Weekend => weekendStart.DayOfWeek == DayOfWeek.Sunday ? weekendStart : weekendStart.AddDays(1),
            _ => r.DueDate ?? keep ?? throw LocationAccess.Invalid("due_date", "required"),
        };

        if (task.Recurrence() is { } rec)
        {
            var first = start ?? date ?? today;
            date = rec.Next(first, first.AddDays(-1)) ?? throw LocationAccess.Invalid("schedule_until", "no_occurrences");
            (task.ScheduleStart, start) = (first, null);
        }

        (task.DuePreset, task.DueStart) = (preset, start);
        task.DueAt = date is { } dd ? LocalTime.ToUtc(dd, timeOfDay ?? EndOfDay, zone) : null;
        task.DueHasTime = date is not null && timeOfDay is not null;
        task.ReopensAt = null;
    }

    private static async Task<IQueryable<TaskItem>> QueryAsync(ModeSyncDbContext db, CurrentUser me, Guid? locationId, Guid? zoneId, CancellationToken ct)
    {
        var query = db.Tasks.Where(VisibleTo(me.UserId));
        if (zoneId is { } zid)
        {
            var zoneLocation = await db.Zones.Where(z => z.Id == zid).Select(z => (Guid?)z.LocationId).SingleOrDefaultAsync(ct)
                ?? throw new AppException(ErrorKind.NotFound, "zone_not_found");
            locationId ??= zoneLocation;
            query = query.Where(t => t.LocationId == zoneLocation).Where(InZone(db, zid));
        }

        return locationId is { } lid ? query.Where(t => t.LocationId == lid) : query;
    }

    private static async Task<Dictionary<Guid, TimeZoneInfo>> TimeZonesAsync(ModeSyncDbContext db, List<TaskItem> tasks, CancellationToken ct)
    {
        var ids = tasks.Select(t => t.LocationId).Distinct().ToList();
        return (await db.Locations.Where(l => ids.Contains(l.Id)).Select(l => new { l.Id, l.TimeZone }).ToListAsync(ct))
            .ToDictionary(l => l.Id, l => LocalTime.Zone(l.TimeZone));
    }

    private static bool MatchesDue(TaskItem t, DueFilter due, DateOnly today, TimeZoneInfo zone, DateTimeOffset now)
    {
        var date = t.DueAt is { } at ? LocalTime.DateOf(at, zone) : (DateOnly?)null;
        var saturday = today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7);
        return due switch
        {
            DueFilter.Overdue => t.Status == TaskState.Todo && t.DueAt < now,
            DueFilter.Today => date == today,
            DueFilter.Tomorrow => date == today.AddDays(1),
            DueFilter.Weekend => date is { } d && (today.DayOfWeek == DayOfWeek.Sunday ? d == today : d >= saturday && d <= saturday.AddDays(1)),
            _ => date is null,
        };
    }

    private static List<TaskResponse> Sort(IEnumerable<TaskItem> tasks, DateTimeOffset now) =>
        tasks.OrderByDescending(t => t.Status == TaskState.Todo && t.DueAt < now).ThenBy(t => t.DueAt ?? DateTimeOffset.MaxValue).ThenBy(t => t.CreatedAt)
            .Select(t => TaskResponse.From(t, now)).ToList();

    internal static async Task<(TaskItem Task, LocationMember Member)> LoadAsync(
        ModeSyncDbContext db, CurrentUser me, Guid id, LocationRole atLeast, bool write, CancellationToken ct)
    {
        var task = await db.Tasks.Where(VisibleTo(me.UserId)).Include(t => t.Zones).Include(t => t.Steps).Include(t => t.Assignees).SingleOrDefaultAsync(t => t.Id == id, ct)
            ?? throw new AppException(ErrorKind.NotFound, "task_not_found");
        var member = await LocationAccess.RequireAsync(db, me, task.LocationId, LocationRole.Viewer, ct);
        var needed = write && task.Visibility == TaskVisibility.Private && task.CreatedBy == me.UserId ? LocationRole.Member : atLeast;
        return member.Role >= needed ? (task, member) : throw new AppException(ErrorKind.Forbidden, "location_role_required");
    }

    internal static void Log(ModeSyncDbContext db, TaskItem task, CurrentUser me, TaskAction action, TimeProvider time,
        Guid? zoneId = null, DateOnly? occurrence = null, string? details = null) =>
        db.TaskActivities.Add(new TaskActivity
        {
            TaskId = task.Id,
            UserId = me.UserId,
            Action = action,
            ZoneId = zoneId,
            OccurrenceDate = occurrence,
            Details = details,
            CreatedAt = time.GetUtcNow(),
        });

    private sealed record CompletedDetails(DateTimeOffset? DueAt, DateOnly? ScheduleStart, Guid? CurrentAssigneeId = null);
}
