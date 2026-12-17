using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Money;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

/// <summary>Сповіщення боргів і бюджетів.</summary>
public static partial class ExpenseEndpoints
{
    /// <summary>Нові борги в контексті до збереження: після збереження передати в <see cref="DebtsCreatedAsync"/>.</summary>
    internal static List<Debt> AddedDebts(ModeSyncDbContext db) =>
        [.. db.ChangeTracker.Entries<Debt>().Where(e => e.State == EntityState.Added).Select(e => e.Entity)];

    /// <summary><c>debt.created</c> боржнику, якщо борг вніс хтось інший.</summary>
    internal static async Task DebtsCreatedAsync(ModeSyncDbContext db, IEnumerable<Debt> debts, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var debt in debts)
        {
            var (_, debtor) = await DebtEndpoints.PartiesAsync(db, debt, ct);
            await DebtAsync(db, debt, "debt.created", debtor, actor, now, ct);
        }
    }

    /// <summary>Сповіщення про борг іншій стороні (<paramref name="to"/>), крім автора дії.</summary>
    internal static async Task DebtAsync(ModeSyncDbContext db, Debt debt, string type, Guid? to, Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        if (to is not { } user)
        {
            return;
        }

        var amount = type == "debt.created" ? debt.Amount : debt.Amount - debt.RemainingAmount;
        var draft = new NotificationDraft(type, "@notify." + type.Replace('.', '_'), await ModuleNotifications.NameAsync(db, actor, ct), "debt", debt.Id,
            Args: [amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), debt.Currency]);
        await ModuleNotifications.SendAsync(db, draft, [user], debt.LocationId, actor, now, ct);
    }

    /// <summary><c>budget.exceeded</c> на порогах попередження (80 %) і 100 % — раз на місяць на поріг.</summary>
    internal static async Task BudgetsAsync(ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var b in await Budgets(db, me, time, ct))
        {
            var step = b.Percent >= 100 ? 100 : b.Percent >= b.WarnAtPercent ? b.WarnAtPercent : 0;
            if (step == 0)
            {
                continue;
            }

            var category = await db.ExpenseCategories.Where(c => c.Id == b.CategoryId).Select(c => c.Name).SingleAsync(ct);
            var draft = new NotificationDraft("budget.exceeded", "@notify.budget_exceeded", TargetType: "budget", TargetId: b.Id,
                DedupKey: $"budget:{b.Id}:{now:yyyy-MM}:{step}", Once: true, Args: [category, b.Percent]);
            List<Guid> to = b.UserId is { } owner ? [owner] : await ModuleNotifications.MembersAsync(db, b.LocationId!.Value, ct);
            await ModuleNotifications.SendAsync(db, draft, to, b.LocationId, null, now, ct);
        }
    }
}
