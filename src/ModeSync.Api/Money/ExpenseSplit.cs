using ModeSync.Application;
using ModeSync.Domain.Money;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

public static partial class ExpenseEndpoints
{
    private static Task SplitAsync(ModeSyncDbContext db, CurrentUser me, Expense e, ExpenseRequest r, bool create, TimeProvider time, CancellationToken ct) => Task.CompletedTask;

    private static Task DropSharesAsync(ModeSyncDbContext db, Expense e, TimeProvider time, CancellationToken ct) => Task.CompletedTask;
}
