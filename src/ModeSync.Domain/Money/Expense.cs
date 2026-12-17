using ModeSync.Domain.Shopping;
using ModeSync.Domain.Users;

namespace ModeSync.Domain.Money;

/// <summary>Витрата: особиста (без локації) або локації. Суми — <c>numeric</c>, валюта поруч (ISO 4217).</summary>
public class Expense : Entity
{
    public const int DescriptionMaxLength = 300;

    public Guid UserId { get; set; }

    /// <summary>Хто фактично платив; <c>null</c> — той, хто вніс.</summary>
    public Guid? PaidBy { get; set; }

    public Guid? LocationId { get; set; }

    public Guid CategoryId { get; set; }

    public decimal Amount { get; set; }

    public required string Currency { get; set; }

    public DateOnly SpentAt { get; set; }

    public string? Description { get; set; }

    public string? RecurrenceRule { get; set; }

    /// <summary>Регулярна витрата, з якої створено цю (наступне повторення).</summary>
    public Guid? TemplateId { get; set; }

    public Guid? ShoppingListId { get; set; }

    public SplitMode SplitMode { get; set; }

    public List<ExpenseTag> Tags { get; } = [];

    public List<ExpenseShare> Shares { get; } = [];

    public Guid Payer => PaidBy ?? UserId;
}

/// <summary>Категорія: системна (<c>user_id</c> і <c>location_id</c> порожні), особиста або спільна для локації; ієрархія через <c>parent_id</c>.</summary>
public class ExpenseCategory
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid? UserId { get; set; }

    public Guid? LocationId { get; set; }

    public Guid? ParentId { get; set; }

    /// <summary>Код системної категорії для перекладу в клієнті.</summary>
    public string? Code { get; set; }

    public required string Name { get; set; }

    public string? Icon { get; set; }

    public string? Color { get; set; }
}

public class Tag
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid UserId { get; set; }

    public Guid? LocationId { get; set; }

    public required string Name { get; set; }
}

public class ExpenseTag
{
    public Guid ExpenseId { get; set; }

    public Guid TagId { get; set; }
}

public enum BudgetPeriod
{
    Month,
}

public enum BudgetState
{
    Ok,
    Warning,
    Exceeded,
}

/// <summary>Необов'язковий місячний ліміт на категорію (з підкатегоріями): особистий або локації.</summary>
public class ExpenseBudget
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid? UserId { get; set; }

    public Guid? LocationId { get; set; }

    public Guid CategoryId { get; set; }

    public BudgetPeriod Period { get; set; }

    public decimal Amount { get; set; }

    public required string Currency { get; set; }

    public int WarnAtPercent { get; set; } = 80;

    public BudgetState StateFor(decimal spent) =>
        spent > Amount ? BudgetState.Exceeded : spent * 100 >= Amount * WarnAtPercent ? BudgetState.Warning : BudgetState.Ok;
}

/// <summary>Частка спільної витрати, що припадає на учасника; для чужих часток створюється борг.</summary>
public class ExpenseShare
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid ExpenseId { get; set; }

    public Guid UserId { get; set; }

    public decimal Amount { get; set; }

    public Guid? DebtId { get; set; }
}

/// <summary>Звіт: перерахунок у валюту користувача за курсом на дату кожної витрати.</summary>
public static class ExpenseReport
{
    public sealed record Line(string Key, decimal Amount, string Currency, DateOnly Date);

    public sealed record Group(string Key, decimal Total, int Count);

    public sealed record Result(string Currency, decimal Total, IReadOnlyList<Group> Groups, int Unconverted);

    /// <summary>
    /// <paramref name="rateOf"/> дає курс валюти до гривні на дату (або найближчу раніше). Витрати без курсу не
    /// додаються в суму, а рахуються в <see cref="Result.Unconverted"/>, щоб звіт не брехав мовчки.
    /// </summary>
    public static Result Build(IEnumerable<Line> lines, string currency, Func<string, DateOnly, decimal?> rateOf)
    {
        var converted = new List<(string Key, decimal Amount)>();
        var unconverted = 0;
        foreach (var line in lines)
        {
            var amount = line.Currency == currency ? line.Amount : Rates.FxMath.Convert(line.Amount, line.Currency, currency, c => rateOf(c, line.Date));
            if (amount is { } a)
            {
                converted.Add((line.Key, a));
            }
            else
            {
                unconverted++;
            }
        }

        var groups = converted.GroupBy(x => x.Key).Select(g => new Group(g.Key, g.Sum(x => x.Amount), g.Count())).OrderByDescending(g => g.Total).ToList();
        return new(currency, converted.Sum(x => x.Amount), groups, unconverted);
    }
}
