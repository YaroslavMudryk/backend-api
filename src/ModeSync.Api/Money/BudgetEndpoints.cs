using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

/// <summary>Необов'язкові місячні бюджети: без них витрати працюють як звичайний облік.</summary>
public static partial class ExpenseEndpoints
{
    /// <summary>Мої й локаційні бюджети з витраченим за поточний місяць (категорія з підкатегоріями) у валюті бюджету.</summary>
    internal static async Task<List<BudgetResponse>> Budgets(ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var budgets = await db.ExpenseBudgets.AsNoTracking()
            .Where(b => b.UserId == userId || (b.LocationId != null && me.LocationIds.Contains(b.LocationId.Value))).ToListAsync(ct);
        if (budgets.Count == 0)
        {
            return [];
        }

        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.FxSource, u.FxRateSide, u.Timezone }).SingleAsync(ct);
        var today = LocalTime.Today(time.GetUtcNow(), LocalTime.Zone(user.Timezone));
        var start = new DateOnly(today.Year, today.Month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var expenses = await db.Expenses.AsNoTracking().Where(VisibleTo(userId, [.. me.LocationIds])).Where(e => e.SpentAt >= start && e.SpentAt <= end).ToListAsync(ct);
        var rateOf = await FxLookup.LoadAsync(db, user.FxSource, user.FxRateSide, [.. expenses.Select(e => e.Currency), .. budgets.Select(b => b.Currency)], start, end, ct);
        var result = new List<BudgetResponse>();
        foreach (var b in budgets)
        {
            var categories = await SubtreeAsync(db, b.CategoryId, ct);
            var scoped = expenses.Where(e => categories.Contains(e.CategoryId)
                && (b.LocationId is { } l ? e.LocationId == l : e.LocationId == null && (e.UserId == userId || e.Payer == userId)));
            var spent = ExpenseReport.Build(scoped.Select(e => new ExpenseReport.Line("", e.Amount, e.Currency, e.SpentAt)), b.Currency, rateOf).Total;
            result.Add(new(b.Id, b.CategoryId, b.LocationId, b.UserId, b.Period, b.Amount, b.Currency, b.WarnAtPercent, spent,
                (int)Math.Floor(spent * 100 / b.Amount), b.StateFor(spent)));
        }

        return result;
    }

    private static async Task<IResult> CreateBudget(BudgetRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        if (request.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, LocationRole.Editor, ct);
        }

        var category = request.CategoryId ?? throw LocationAccess.Invalid("category_id", "required");
        var budget = new ExpenseBudget
        {
            UserId = request.LocationId is null ? me.UserId : null,
            LocationId = request.LocationId,
            CategoryId = await CategoryVisibleAsync(db, me, category, ct) ? category : throw LocationAccess.Invalid("category_id", "not_found"),
            Currency = ShoppingEndpoints.Currency(request.Currency ?? "UAH"),
        };
        ApplyBudget(budget, request, create: true);
        db.ExpenseBudgets.Add(budget);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/budgets/{budget.Id}", (await Budgets(db, me, time, ct)).Single(b => b.Id == budget.Id));
    }

    private static async Task<BudgetResponse> UpdateBudget(Guid id, BudgetRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var budget = await LoadBudgetAsync(db, me, id, ct);
        ApplyBudget(budget, request, create: false);
        budget.Currency = request.Currency is null ? budget.Currency : ShoppingEndpoints.Currency(request.Currency);
        await db.SaveChangesAsync(ct);
        return (await Budgets(db, me, time, ct)).Single(b => b.Id == id);
    }

    private static async Task<IResult> DeleteBudget(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        db.ExpenseBudgets.Remove(await LoadBudgetAsync(db, me, id, ct));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static void ApplyBudget(ExpenseBudget budget, BudgetRequest r, bool create)
    {
        if (create || r.Amount is not null)
        {
            budget.Amount = r.Amount is > 0 and var a ? a : throw LocationAccess.Invalid("amount", "must_be_positive");
        }

        budget.WarnAtPercent = r.WarnAtPercent is { } w ? w is >= 1 and <= 100 ? w : throw LocationAccess.Invalid("warn_at_percent", "range_1_100") : budget.WarnAtPercent;
    }

    private static async Task<ExpenseBudget> LoadBudgetAsync(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct)
    {
        var budget = await db.ExpenseBudgets.SingleOrDefaultAsync(b => b.Id == id && (b.UserId == me.UserId || (b.LocationId != null && me.LocationIds.Contains(b.LocationId.Value))), ct)
            ?? throw new AppException(ErrorKind.NotFound, "budget_not_found");
        if (budget.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, LocationRole.Editor, ct);
        }

        return budget;
    }
}
