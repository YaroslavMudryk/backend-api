namespace ModeSync.Domain.Tasks;

public enum AssigneeMode
{
    None,
    Users,

    /// <summary>Усі учасники локації, що можуть виконувати справи, зокрема ті, хто приєднається пізніше.</summary>
    AllMembers,
}

public enum CompletionRule
{
    /// <summary>Достатньо одного: хтось зробив — справа закрита для всіх.</summary>
    Any,

    /// <summary>Кожен відповідальний відмічає своє виконання.</summary>
    Each,
}

public enum AssigneeOrder
{
    Fixed,
    Rotate,

    /// <summary>«Циганський барабан»: на кожен повтор сервер випадково обирає одного.</summary>
    Random,
}

public enum DrawStatus
{
    Confirmed,
    Respun,
    Pending,
}

public class TaskAssignee
{
    public Guid TaskId { get; set; }

    public Guid UserId { get; set; }

    public int? RotationOrder { get; set; }

    /// <summary>Для <see cref="CompletionRule.Each"/>; скидається на новому повторі.</summary>
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>Одне крутіння барабана. Записи лише додаються; змінюється тільки статус (підтверджено / перекручено).</summary>
public class TaskDrawSpin
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TaskId { get; set; }

    public DateOnly OccurrenceDate { get; set; }

    public int AttemptNo { get; set; }

    public Guid ResultUserId { get; set; }

    /// <summary><c>null</c> — сервер сам для нового повтору.</summary>
    public Guid? SpunBy { get; set; }

    public DateTimeOffset SpunAt { get; set; }

    /// <summary>JSON <c>[{"user_id", "weight"}]</c> на момент крутіння — щоб перевірити чесність.</summary>
    public required string Candidates { get; set; }

    public DrawStatus Status { get; set; }

    public Guid? ConfirmedBy { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }
}

public sealed record DrawCandidate(Guid UserId, int Weight);

public static class Assignment
{
    public const int FairnessWindow = 10;

    /// <summary>Наступний у черзі після поточного; після останнього — знову перший.</summary>
    public static Guid? NextInRotation(IReadOnlyList<Guid> order, Guid? current)
    {
        if (order.Count == 0)
        {
            return null;
        }

        var index = current is { } c ? order.ToList().IndexOf(c) : -1;
        return order[(index + 1) % order.Count];
    }

    /// <summary>
    /// Ваги барабана: хто рідше виконував справу за останні <see cref="FairnessWindow"/> разів, має більшу вагу
    /// (<c>11 − скільки разів виконав</c>); той, хто випав минулого разу, не випадає двічі поспіль (вага 0), якщо є з кого обирати.
    /// </summary>
    public static IReadOnlyList<DrawCandidate> DrawCandidates(IReadOnlyList<Guid> users, IEnumerable<Guid> recentCompleters, Guid? previous)
    {
        var counts = recentCompleters.Take(FairnessWindow).GroupBy(u => u).ToDictionary(g => g.Key, g => g.Count());
        return users.Distinct()
            .Select(u => new DrawCandidate(u, users.Count > 1 && u == previous ? 0 : FairnessWindow + 1 - counts.GetValueOrDefault(u)))
            .ToList();
    }

    /// <param name="random">Випадкове число від 0 до суми ваг (не включно); у бою — <c>RandomNumberGenerator.GetInt32</c>.</param>
    public static Guid Pick(IReadOnlyList<DrawCandidate> candidates, Func<int, int> random)
    {
        var roll = random(candidates.Sum(c => c.Weight));
        foreach (var candidate in candidates)
        {
            if ((roll -= candidate.Weight) < 0)
            {
                return candidate.UserId;
            }
        }

        throw new InvalidOperationException("No candidates with positive weight");
    }
}
