namespace ModeSync.Domain.Jobs;

public enum JobRunTrigger
{
    Schedule,
    Manual,
    Retry,
    Misfire,
}

public enum JobRunStatus
{
    Running,
    Succeeded,
    SucceededWithWarnings,
    Failed,
    Cancelled,
    Skipped,
    Abandoned,
}

public enum JobLogLevel
{
    Info,
    Warn,
    Error,
}

/// <summary>Один запуск фонової задачі (modesync.md, «Журнал виконання фонових задач»).</summary>
public sealed class JobRun
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string JobKey { get; set; }

    public JobRunTrigger Trigger { get; set; }

    /// <summary>Адмін, що запустив вручну.</summary>
    public Guid? TriggeredBy { get; set; }

    public required string Node { get; set; }

    public int Attempt { get; set; } = 1;

    public Guid? RetryOfRunId { get; set; }

    public JobRunStatus Status { get; set; }

    /// <summary>Ключ партиціонування (партиція на день).</summary>
    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public int? DurationMs { get; set; }

    /// <summary>Початок + таймаут задачі; після нього сторож позначає RUNNING як ABANDONED.</summary>
    public DateTimeOffset DeadlineAt { get; set; }

    public int ItemsTotal { get; set; }

    public int ItemsSucceeded { get; set; }

    public int ItemsWarned { get; set; }

    public int ItemsFailed { get; set; }

    public int ItemsSkipped { get; set; }

    public string? Summary { get; set; }

    /// <summary>JSON-об'єкт метрик задачі, наприклад <c>{"api_requests": 2}</c>.</summary>
    public string? Metrics { get; set; }

    public int WarningsCount { get; set; }

    public int ErrorsCount { get; set; }

    public string? ErrorType { get; set; }

    public string? ErrorMessage { get; set; }

    public string? StackTrace { get; set; }

    public required string CorrelationId { get; set; }
}

/// <summary>Рядок журналу кроків запуску. До 500 на запуск.</summary>
public sealed class JobRunLogEntry
{
    public long Id { get; set; }

    public Guid JobRunId { get; set; }

    /// <summary>Ключ партиціонування (партиція на день).</summary>
    public DateTimeOffset At { get; set; }

    public JobLogLevel Level { get; set; }

    public required string Message { get; set; }

    /// <summary>JSON з деталями кроку, наприклад <c>{"location_id": "..."}</c>.</summary>
    public string? Data { get; set; }
}

/// <summary>Зведення запусків задачі за день; зберігається рік.</summary>
public sealed class JobDailyStat
{
    public required string JobKey { get; set; }

    public DateOnly Date { get; set; }

    public int Succeeded { get; set; }

    public int SucceededWithWarnings { get; set; }

    public int Failed { get; set; }

    public int Cancelled { get; set; }

    public int Skipped { get; set; }

    public int Abandoned { get; set; }

    public int P50Ms { get; set; }

    public int P95Ms { get; set; }

    public int MaxMs { get; set; }
}
