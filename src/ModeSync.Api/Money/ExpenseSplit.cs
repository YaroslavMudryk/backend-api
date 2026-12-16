using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Money;
using ModeSync.Domain.Shopping;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

/// <summary>Розподіл спільної витрати: частки до копійки, а кожна чужа частка — борг перед платником.</summary>
public static partial class ExpenseEndpoints
{
    private static async Task SplitAsync(ModeSyncDbContext db, CurrentUser me, Expense e, ExpenseRequest r, bool create, TimeProvider time, CancellationToken ct)
    {
        var resplit = r.SplitMode is not null || r.UserIds is not null || r.Shares is not null
            || (!create && e.SplitMode != SplitMode.None && (r.Amount is not null || r.PaidBy is not null));
        if (!resplit)
        {
            return;
        }

        var mode = r.SplitMode ?? e.SplitMode;
        await DropSharesAsync(db, e, time, ct);
        e.SplitMode = mode;
        if (mode == SplitMode.None)
        {
            return;
        }

        var location = e.LocationId ?? throw LocationAccess.Invalid("location_id", "required_for_split");
        var members = await db.LocationMembers.Where(m => m.LocationId == location).OrderBy(m => m.JoinedAt).Select(m => m.UserId).ToListAsync(ct);
        IReadOnlyList<Guid> users = mode switch
        {
            SplitMode.EqualAll => members,
            SplitMode.EqualSelected => [.. (r.UserIds ?? []).Distinct()],
            _ => [.. (r.Shares ?? new Dictionary<Guid, decimal>()).Keys],
        };
        if (users.Any(u => !members.Contains(u)))
        {
            throw LocationAccess.Invalid(mode == SplitMode.EqualSelected ? "user_ids" : "shares", "not_a_member");
        }

        Dictionary<Guid, decimal> shares;
        try
        {
            shares = SplitMath.Split(e.Amount, mode, users, r.Shares);
        }
        catch (ArgumentException ex)
        {
            throw LocationAccess.Invalid(mode == SplitMode.EqualSelected ? "user_ids" : "shares", ex.Message.Split(' ')[0]);
        }

        var now = time.GetUtcNow();
        foreach (var (user, amount) in shares)
        {
            var share = new ExpenseShare { ExpenseId = e.Id, UserId = user, Amount = amount };
            if (user != e.Payer)
            {
                var debt = await DebtEndpoints.OpenAsync(db, e.Payer, user, amount, e.Currency, e.Description, e.Id, e.LocationId, now, ct);
                share.DebtId = debt.Id;
            }

            db.ExpenseShares.Add(share);
            e.Shares.Add(share);
        }
    }

    /// <summary>Прибрати частки й їхні борги; якщо за боргом уже є погашення — змінювати розподіл не можна.</summary>
    private static async Task DropSharesAsync(ModeSyncDbContext db, Expense e, TimeProvider time, CancellationToken ct)
    {
        var shares = await db.ExpenseShares.Where(s => s.ExpenseId == e.Id).ToListAsync(ct);
        var debtIds = shares.Where(s => s.DebtId != null).Select(s => s.DebtId!.Value).ToList();
        if (debtIds.Count > 0 && await db.DebtPayments.AnyAsync(p => debtIds.Contains(p.DebtId), ct))
        {
            throw new AppException(ErrorKind.Conflict, "expense_has_payments");
        }

        db.ExpenseShares.RemoveRange(shares);
        e.Shares.Clear();
        db.Debts.RemoveRange(await db.Debts.Where(d => debtIds.Contains(d.Id)).ToListAsync(ct));
    }
}
