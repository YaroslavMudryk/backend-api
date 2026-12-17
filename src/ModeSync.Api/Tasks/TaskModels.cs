using ModeSync.Domain.Tasks;

namespace ModeSync.Api.Tasks;

/// <summary>
/// Створення (<c>location_id</c> обов'язковий) і зміна справи: при зміні враховуються лише передані поля.
/// Термін: <c>due_preset</c> плюс <c>due_date</c> / <c>due_time</c> для <c>CUSTOM</c>; у повторюваної справи він задає першу дату.
/// </summary>
public sealed record TaskRequest(
    Guid? LocationId = null,
    string? Title = null,
    string? Description = null,
    TaskType? Type = null,
    TaskVisibility? Visibility = null,
    ZoneScope? ZoneScope = null,
    IReadOnlyList<Guid>? ZoneIds = null,
    Guid? ZoneGroupId = null,
    string? ScopeLabel = null,
    string? PlaceText = null,
    bool? PerZoneCompletion = null,
    ScheduleType? ScheduleType = null,
    int? ScheduleInterval = null,
    IReadOnlyList<string>? ScheduleWeekdays = null,
    int? ScheduleMonthDay = null,
    string? ScheduleMonthWeekday = null,
    ScheduleAnchor? ScheduleAnchor = null,
    string? RecurrenceRule = null,
    DateOnly? ScheduleUntil = null,
    DuePreset? DuePreset = null,
    DateOnly? DueDate = null,
    TimeOnly? DueTime = null,
    bool? RequiresPower = null,
    bool? AllowedDuringAlert = null,
    bool? IsEmergencyAction = null,
    IReadOnlyList<string>? Steps = null);

/// <summary>Одним рядком: решта з поточного контексту (активна локація й кімната).</summary>
/// <param name="Until">Новий термін; має бути в майбутньому.</param>
public sealed record SnoozeTaskRequest(DateTimeOffset? Until);

public sealed record QuickTaskRequest(string? Title, DuePreset DuePreset = DuePreset.None, Guid? LocationId = null);

public sealed record StepRequest(string? Title = null, bool? IsDone = null, int? SortOrder = null);

public sealed record StepResponse(Guid Id, string Title, int SortOrder, bool IsDone);

public sealed record TaskZoneResponse(Guid ZoneId, DateTimeOffset? CompletedAt, Guid? CompletedBy);

public sealed record TaskAssigneeResponse(Guid UserId, int? RotationOrder, DateTimeOffset? CompletedAt);

public sealed record TaskActivityResponse(Guid Id, TaskAction Action, Guid? UserId, Guid? ZoneId, DateOnly? OccurrenceDate, DateTimeOffset CreatedAt);

/// <param name="NextOccurrences">Наступні 5 дат повторення (лише в <c>GET /tasks/{id}</c>).</param>
public sealed record TaskResponse(
    Guid Id,
    Guid LocationId,
    string Title,
    string? Description,
    TaskType Type,
    TaskVisibility Visibility,
    TaskState Status,
    ZoneScope ZoneScope,
    IReadOnlyList<TaskZoneResponse> Zones,
    Guid? ZoneGroupId,
    string? ScopeLabel,
    string? PlaceText,
    bool PerZoneCompletion,
    ScheduleType? ScheduleType,
    int ScheduleInterval,
    IReadOnlyList<string>? ScheduleWeekdays,
    int? ScheduleMonthDay,
    string? ScheduleMonthWeekday,
    ScheduleAnchor ScheduleAnchor,
    string? RecurrenceRule,
    DateOnly? ScheduleUntil,
    DuePreset DuePreset,
    DateOnly? DueStart,
    DateTimeOffset? DueAt,
    bool DueHasTime,
    bool IsOverdue,
    bool RequiresPower,
    bool AllowedDuringAlert,
    bool IsEmergencyAction,
    DateTimeOffset? CompletedAt,
    Guid? CompletedBy,
    Guid CreatedBy,
    AssigneeMode AssigneeMode,
    CompletionRule CompletionRule,
    AssigneeOrder AssigneeOrder,
    bool RotateAssignees,
    Guid? CurrentAssigneeId,
    IReadOnlyList<TaskAssigneeResponse> Assignees,
    IReadOnlyList<StepResponse> Steps,
    long Version,
    IReadOnlyList<DateOnly>? NextOccurrences = null)
{
    public static TaskResponse From(TaskItem t, DateTimeOffset now) => new(
        t.Id, t.LocationId, t.Title, t.Description, t.Type, t.Visibility, t.Status, t.ZoneScope,
        t.Zones.Select(z => new TaskZoneResponse(z.ZoneId, z.CompletedAt, z.CompletedBy)).ToList(),
        t.ZoneGroupId, t.ScopeLabel, t.PlaceText, t.PerZoneCompletion, t.ScheduleType, t.ScheduleInterval, t.ScheduleWeekdays,
        t.ScheduleMonthDay, t.ScheduleMonthWeekday, t.ScheduleAnchor, t.RecurrenceRule, t.ScheduleUntil, t.DuePreset, t.DueStart, t.DueAt,
        t.DueHasTime, t.Status == TaskState.Todo && t.DueAt < now, t.RequiresPower, t.AllowedDuringAlert, t.IsEmergencyAction,
        t.CompletedAt, t.CompletedBy, t.CreatedBy, t.AssigneeMode, t.CompletionRule, t.AssigneeOrder, t.RotateAssignees, t.CurrentAssigneeId,
        t.Assignees.OrderBy(a => a.RotationOrder).Select(a => new TaskAssigneeResponse(a.UserId, a.RotationOrder, a.CompletedAt)).ToList(),
        t.Steps.OrderBy(s => s.SortOrder).Select(s => new StepResponse(s.Id, s.Title, s.SortOrder, s.IsDone)).ToList(),
        t.Version);
}
