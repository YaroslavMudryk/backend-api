using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModeSync.Domain.Jobs;

namespace ModeSync.Jobs;

/// <summary>
/// Те, через що задача звітує про свій запуск: журнал кроків, лічильники елементів, метрики й резюме.
/// Кожен рядок журналу одразу йде і в загальні логи (з <c>job_run_id</c> з контексту логування).
/// </summary>
public sealed class JobRunContext(Guid runId, DateTimeOffset startedAt, string correlationId, ILogger logger, TimeProvider time)
{
    /// <summary>Ліміт рядків журналу на запуск, включно з підсумковим «ще N подібних».</summary>
    public const int MaxLogEntries = 500;

    private readonly List<JobRunLogEntry> entries = [];
    private readonly Dictionary<JobLogLevel, int> suppressed = [];

    public Guid RunId { get; } = runId;

    public DateTimeOffset StartedAt { get; } = startedAt;

    public string CorrelationId { get; } = correlationId;

    public int ItemsTotal { get; set; }

    public int ItemsSucceeded { get; private set; }

    public int ItemsWarned { get; private set; }

    public int ItemsFailed { get; private set; }

    public int ItemsSkipped { get; private set; }

    public int WarningsCount { get; private set; }

    public int ErrorsCount { get; private set; }

    public Dictionary<string, long> Metrics { get; } = [];

    /// <summary>Коротке резюме для списку запусків, наприклад «Оновлено 3 черги».</summary>
    public string? Summary { get; set; }

    /// <summary>Задача перевищила свій таймаут.</summary>
    public bool TimedOut { get; internal set; }

    public void Info(string message, object? data = null) => Log(JobLogLevel.Info, message, data);

    public void Warn(string message, object? data = null) => Log(JobLogLevel.Warn, message, data);

    public void Error(string message, object? data = null) => Log(JobLogLevel.Error, message, data);

    public void ItemSucceeded(int count = 1) => ItemsSucceeded += count;

    public void ItemWarned(int count = 1) => ItemsWarned += count;

    public void ItemFailed(int count = 1) => ItemsFailed += count;

    public void ItemSkipped(int count = 1) => ItemsSkipped += count;

    public void Metric(string name, long delta = 1) => Metrics[name] = Metrics.GetValueOrDefault(name) + delta;

    /// <summary>Підсумковий статус за правилами modesync.md.</summary>
    public JobRunStatus DecideStatus(Exception? error, bool cancelled) =>
        error is not null || TimedOut ? JobRunStatus.Failed
        : cancelled ? JobRunStatus.Cancelled
        : WarningsCount > 0 || ErrorsCount > 0 || ItemsWarned > 0 || ItemsFailed > 0 ? JobRunStatus.SucceededWithWarnings
        : JobRunStatus.Succeeded;

    /// <summary>Рядки журналу для збереження; понад ліміт — один підсумковий рядок.</summary>
    public IReadOnlyList<JobRunLogEntry> LogEntries()
    {
        if (suppressed.Count == 0)
        {
            return entries;
        }

        var worst = suppressed.Keys.Max();
        var counts = string.Join(", ", suppressed.OrderBy(p => p.Key).Select(p => $"{p.Key}: {p.Value}"));
        return [.. entries, NewEntry(worst, $"… and {suppressed.Values.Sum()} more similar entries ({counts})", null)];
    }

    private void Log(JobLogLevel level, string message, object? data)
    {
        if (level == JobLogLevel.Warn)
        {
            WarningsCount++;
        }
        else if (level == JobLogLevel.Error)
        {
            ErrorsCount++;
        }

        var json = data is null ? null : JsonSerializer.Serialize(data);
        var logLevel = level switch
        {
            JobLogLevel.Warn => LogLevel.Warning,
            JobLogLevel.Error => LogLevel.Error,
            _ => LogLevel.Information,
        };
#pragma warning disable CA1848, CA1873, CA2254 // повідомлення задачі — дані, а не шаблон; частота низька
        logger.Log(logLevel, "{JobMessage} {JobData}", message, json);
#pragma warning restore CA1848, CA1873, CA2254

        if (entries.Count < MaxLogEntries - 1)
        {
            entries.Add(NewEntry(level, message, json));
        }
        else
        {
            suppressed[level] = suppressed.GetValueOrDefault(level) + 1;
        }
    }

    private JobRunLogEntry NewEntry(JobLogLevel level, string message, string? data) => new()
    {
        JobRunId = RunId,
        At = time.GetUtcNow(),
        Level = level,
        Message = message,
        Data = data,
    };
}
