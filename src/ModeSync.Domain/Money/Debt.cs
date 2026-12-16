using ModeSync.Domain.Shopping;

namespace ModeSync.Domain.Money;

public enum DebtDirection
{
    /// <summary>Я винен контакту.</summary>
    IOwe,

    /// <summary>Контакт винен мені.</summary>
    OwesMe,
}

public enum DebtStatus
{
    Open,
    PartiallyPaid,
    Settled,
    Forgiven,
}

public enum PaymentConfirmation
{
    NotRequired,
    Pending,
    Confirmed,
    Disputed,
}

public enum DebtEventKind
{
    Created,
    Edited,
    Payment,
    Confirmed,
    Disputed,
    Settled,
    Forgiven,
    Netted,
}

/// <summary>Людина для розрахунків у межах акаунта; <see cref="LinkedUserId"/> — якщо вона зареєстрована.</summary>
public class Contact : Entity
{
    public const int NameMaxLength = 80;

    public Guid UserId { get; set; }

    public Guid? LinkedUserId { get; set; }

    public required string Name { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Note { get; set; }
}

/// <summary>
/// Борг з погляду власника (<see cref="UserId"/>). Якщо контакт — зареєстрований користувач, той бачить цей самий борг
/// з протилежним напрямком. Створюється без підтвердження іншої сторони.
/// </summary>
public class Debt : Entity
{
    public Guid UserId { get; set; }

    public Guid ContactId { get; set; }

    public DebtDirection Direction { get; set; }

    public decimal Amount { get; set; }

    public required string Currency { get; set; }

    public decimal RemainingAmount { get; set; }

    public string? Description { get; set; }

    public DebtStatus Status { get; set; }

    public DateTimeOffset BorrowedAt { get; set; }

    public DateTimeOffset? DueAt { get; set; }

    public DateTimeOffset? SettledAt { get; set; }

    /// <summary>Спільна витрата, з частки якої створено борг.</summary>
    public Guid? ExpenseId { get; set; }

    /// <summary>Локація витрати — для зведення «хто кому винен» у локації.</summary>
    public Guid? LocationId { get; set; }

    public List<DebtPayment> Payments { get; } = [];

    public List<DebtEvent> Events { get; } = [];

    public bool AwaitingConfirmation => Payments.Any(p => p.ConfirmationStatus == PaymentConfirmation.Pending);

    /// <summary>
    /// Залишок — сума мінус погашення (крім оскаржених); непідтверджене погашення зараховане, але борг закривається
    /// лише після підтвердження всіх погашень.
    /// </summary>
    public void Recalculate(DateTimeOffset now)
    {
        RemainingAmount = Amount - Payments.Where(p => p.ConfirmationStatus != PaymentConfirmation.Disputed).Sum(p => p.Amount);
        if (Status == DebtStatus.Forgiven)
        {
            return;
        }

        var settled = RemainingAmount <= 0 && !AwaitingConfirmation;
        Status = settled ? DebtStatus.Settled : RemainingAmount == Amount ? DebtStatus.Open : DebtStatus.PartiallyPaid;
        SettledAt = settled ? SettledAt ?? now : null;
    }
}

public class DebtPayment
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid DebtId { get; set; }

    public decimal Amount { get; set; }

    public DateTimeOffset PaidAt { get; set; }

    public string? Note { get; set; }

    public Guid RecordedBy { get; set; }

    public PaymentConfirmation ConfirmationStatus { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }
}

/// <summary>Історія боргу: кожна зміна з автором і сумою.</summary>
public class DebtEvent
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid DebtId { get; set; }

    public DebtEventKind Kind { get; set; }

    public decimal? Amount { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset At { get; set; }

    public string? Note { get; set; }
}

/// <summary>Розподіл суми між учасниками до копійки.</summary>
public static class SplitMath
{
    /// <summary>
    /// Порівну: кожному сума, округлена вниз до копійки, а залишок копійок — останнім у списку
    /// (100 на трьох — 33,33 + 33,33 + 33,34). Відсотки — так само; суми — мають точно дорівнювати загальній.
    /// </summary>
    public static Dictionary<Guid, decimal> Split(decimal amount, SplitMode mode, IReadOnlyList<Guid> users, IReadOnlyDictionary<Guid, decimal>? values = null)
    {
        switch (mode)
        {
            case SplitMode.EqualAll or SplitMode.EqualSelected:
                if (users.Count == 0)
                {
                    throw new ArgumentException("users_required", nameof(users));
                }

                return Distribute(amount, [.. users.Select(u => (u, 1m))]);

            case SplitMode.Percent:
                var percents = values ?? throw new ArgumentException("shares_required", nameof(values));
                if (percents.Count == 0 || percents.Values.Any(p => p <= 0) || percents.Values.Sum() != 100)
                {
                    throw new ArgumentException("percents_must_total_100", nameof(values));
                }

                return Distribute(amount, [.. percents.Select(p => (p.Key, p.Value))]);

            case SplitMode.CustomAmounts:
                var amounts = values ?? throw new ArgumentException("shares_required", nameof(values));
                if (amounts.Count == 0 || amounts.Values.Any(a => a <= 0 || decimal.Round(a, 2) != a) || amounts.Values.Sum() != amount)
                {
                    throw new ArgumentException("amounts_must_total_amount", nameof(values));
                }

                return amounts.ToDictionary();

            default:
                return [];
        }
    }

    private static Dictionary<Guid, decimal> Distribute(decimal amount, List<(Guid User, decimal Weight)> weights)
    {
        var total = weights.Sum(w => w.Weight);
        var cents = (long)decimal.Round(amount * 100);
        var parts = weights.Select(w => (w.User, Cents: (long)Math.Floor(cents * w.Weight / total))).ToList();
        var left = cents - parts.Sum(p => p.Cents);
        for (var i = parts.Count - 1; left > 0; i = (i - 1 + parts.Count) % parts.Count, left--)
        {
            parts[i] = (parts[i].User, parts[i].Cents + 1);
        }

        return parts.ToDictionary(p => p.User, p => p.Cents / 100m);
    }
}
