using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Money;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Shopping;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Shopping;

public sealed record PurchaseRequest(decimal? Amount = null, string? Currency = null, Guid? CategoryId = null, SplitMode? SplitMode = null, IReadOnlyList<Guid>? UserIds = null);

public sealed record PurchaseResponse(ShoppingListResponse List, ExpenseResponse? Expense);

/// <summary>Купівля: товар чи весь список стає витратою локації, а частки інших — боргами перед покупцем.</summary>
public static partial class ShoppingEndpoints
{
    /// <summary>Позначити товар купленим і записати витрату на його фактичну ціну (або передану суму).</summary>
    private static async Task<PurchaseResponse> Purchase(Guid id, PurchaseRequest? body, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var request = body ?? new PurchaseRequest();
        var listId = await db.ShoppingItems.Where(i => i.Id == id).Select(i => (Guid?)i.ListId).SingleOrDefaultAsync(ct)
            ?? throw new AppException(ErrorKind.NotFound, "shopping_item_not_found");
        var (list, _) = await LoadAsync(db, me, listId, LocationRole.Member, ct);
        var item = list.Items.Single(i => i.Id == id);
        if (item.ExpenseId is not null)
        {
            throw new AppException(ErrorKind.Conflict, "already_purchased");
        }

        var amount = request.Amount ?? item.ActualPrice ?? item.EstimatedPrice ?? throw LocationAccess.Invalid("amount", "required");
        var expense = await BuyAsync(db, me, list, [item], amount, request, item.SplitMode, item.SplitUserIds, item.Name, time, ct);
        return new(ShoppingListResponse.From(list, time.GetUtcNow(), withItems: true), await ExpenseEndpoints.ResponseAsync(db, expense, ct));
    }

    /// <summary>
    /// Завершити список: невикуплені позиції лишаються як є, куплені без власної витрати — одна витрата на суму їхніх цін
    /// (або передану). Без суми список просто закривається.
    /// </summary>
    private static async Task<PurchaseResponse> Complete(Guid id, PurchaseRequest? body, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var request = body ?? new PurchaseRequest();
        var (list, _) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        var items = list.Items.Where(i => i.IsBought && i.ExpenseId is null).ToList();
        var amount = request.Amount ?? (items.Count > 0 && items.All(i => (i.ActualPrice ?? i.EstimatedPrice) is not null)
            ? items.Sum(i => (i.ActualPrice ?? i.EstimatedPrice)!.Value) : null);
        Domain.Money.Expense? expense = null;
        if (amount is { } total && list.ExpenseId is null)
        {
            expense = await BuyAsync(db, me, list, items, total, request, list.DefaultSplitMode, list.DefaultSplitUserIds, list.Title, time, ct);
            list.ExpenseId = expense.Id;
        }

        list.Status = ShoppingListStatus.Completed;
        await db.SaveChangesAsync(ct);
        return new(ShoppingListResponse.From(list, time.GetUtcNow(), withItems: true), expense is null ? null : await ExpenseEndpoints.ResponseAsync(db, expense, ct));
    }

    private static async Task<Domain.Money.Expense> BuyAsync(
        ModeSyncDbContext db, CurrentUser me, ShoppingList list, List<ShoppingItem> items, decimal amount, PurchaseRequest r,
        SplitMode? itemMode, List<Guid>? itemUsers, string description, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var mode = r.SplitMode ?? itemMode ?? list.DefaultSplitMode;
        var users = r.UserIds ?? (itemUsers is { Count: > 0 } ? itemUsers : list.DefaultSplitUserIds);
        var expense = await ExpenseEndpoints.CreateAsync(new ExpenseRequest(
            Amount: amount, Currency: r.Currency ?? list.Currency, Description: description,
            CategoryId: r.CategoryId ?? list.DefaultCategoryId ?? ExpenseCategoryDefaults.Groceries, LocationId: list.LocationId,
            SplitMode: mode, UserIds: users), db, me, time, ct);
        expense.ShoppingListId = list.Id;
        foreach (var item in items)
        {
            (item.ExpenseId, item.IsBought) = (expense.Id, true);
            item.BoughtBy ??= me.UserId;
            item.BoughtAt ??= now;
        }

        await db.SaveChangesAsync(ct);
        return expense;
    }
}
