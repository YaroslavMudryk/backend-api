using ModeSync.Domain.Locations;

namespace ModeSync.Domain.Tasks;

public enum TaskType
{
    OneOff,
    Recurring,
}

public enum TaskVisibility
{
    Shared,

    /// <summary>Автор і відповідальні.</summary>
    Assignees,

    /// <summary>Лише автор, навіть у спільній локації.</summary>
    Private,
}

public enum TaskState
{
    Todo,
    Done,
    Snoozed,
}

public enum ZoneScope
{
    Location,
    Zones,
    ZoneGroup,

    /// <summary>Місце своїми словами замість кімнат (<see cref="TaskItem.PlaceText"/>).</summary>
    CustomPlace,
}

public enum DuePreset
{
    None,
    Today,
    Tomorrow,
    Weekend,
    Custom,
}

public enum TaskAction
{
    Created,
    Completed,
    ZoneCompleted,
    Snoozed,
    Reopened,
    Assigned,
    Updated,
}

/// <summary>
/// Справа: разова або повторювана. Повторювана — один запис: після виконання <see cref="DueAt"/> переходить на наступну
/// дату розкладу, справа стає <see cref="TaskState.Done"/> і знову відкривається о <see cref="ReopensAt"/> (північ дня
/// наступного повтору в часовому поясі локації) задачею <c>TaskRecurrenceJob</c>.
/// </summary>
public class TaskItem : Entity, ILocationScoped
{
    public const int TitleMaxLength = 200;
    public const int PlaceTextMaxLength = 60;

    public Guid LocationId { get; set; }

    public ZoneScope ZoneScope { get; set; }

    public Guid? ZoneGroupId { get; set; }

    public string? ScopeLabel { get; set; }

    public string? PlaceText { get; set; }

    public required string Title { get; set; }

    public string? Description { get; set; }

    public TaskType Type { get; set; }

    public TaskVisibility Visibility { get; set; }

    public bool PerZoneCompletion { get; set; }

    public TaskState Status { get; set; }

    public ScheduleType? ScheduleType { get; set; }

    public int ScheduleInterval { get; set; } = 1;

    public List<string>? ScheduleWeekdays { get; set; }

    public int? ScheduleMonthDay { get; set; }

    public string? ScheduleMonthWeekday { get; set; }

    public ScheduleAnchor ScheduleAnchor { get; set; }

    public string? RecurrenceRule { get; set; }

    /// <summary>Опорна дата розкладу: від неї рахуються «кожні N» (перша дата або день останнього виконання).</summary>
    public DateOnly? ScheduleStart { get; set; }

    public DateOnly? ScheduleUntil { get; set; }

    public bool RequiresPower { get; set; }

    public bool AllowedDuringAlert { get; set; } = true;

    public bool IsEmergencyAction { get; set; }

    public DuePreset DuePreset { get; set; }

    public DateOnly? DueStart { get; set; }

    public DateTimeOffset? DueAt { get; set; }

    public bool DueHasTime { get; set; }

    public DateTimeOffset? ReopensAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public Guid? CompletedBy { get; set; }

    public Guid CreatedBy { get; set; }

    public AssigneeMode AssigneeMode { get; set; }

    public CompletionRule CompletionRule { get; set; }

    public AssigneeOrder AssigneeOrder { get; set; }

    /// <summary>Те саме, що <c>AssigneeOrder == ROTATE</c>; лишено як у специфікації.</summary>
    public bool RotateAssignees { get; set; }

    /// <summary>Чия черга зараз (чергування) або кого обрав барабан.</summary>
    public Guid? CurrentAssigneeId { get; set; }

    public List<TaskZone> Zones { get; } = [];

    public List<TaskAssignee> Assignees { get; } = [];

    public List<TaskStep> Steps { get; } = [];

    public Recurrence? Recurrence() =>
        Type == TaskType.Recurring && ScheduleType is { } type
            ? Tasks.Recurrence.From(type, ScheduleInterval, ScheduleWeekdays, ScheduleMonthDay, ScheduleMonthWeekday, RecurrenceRule, ScheduleUntil, out _)
            : null;
}

public class TaskZone
{
    public Guid TaskId { get; set; }

    public Guid ZoneId { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public Guid? CompletedBy { get; set; }
}

public class TaskStep : Entity
{
    public Guid TaskId { get; set; }

    public required string Title { get; set; }

    public int SortOrder { get; set; }

    public bool IsDone { get; set; }
}

/// <summary>Історія справи: створення, виконання, відкриття, зміни.</summary>
public class TaskActivity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TaskId { get; set; }

    public Guid? UserId { get; set; }

    public TaskAction Action { get; set; }

    public Guid? ZoneId { get; set; }

    public DateOnly? OccurrenceDate { get; set; }

    /// <summary>JSON; для <see cref="TaskAction.Completed"/> — попередній термін, щоб відмітку можна було скасувати.</summary>
    public string? Details { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
