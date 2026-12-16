using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ModeSync.Application;
using ModeSync.Domain;

namespace ModeSync.Infrastructure.Persistence;

/// <summary>
/// Перед збереженням ставить часові поля, автора й версію, а видалення перетворює на м'яке.
/// Масові <c>ExecuteUpdate</c> / <c>ExecuteDelete</c> його оминають — вони для службових задач.
/// </summary>
public sealed class EntityStampInterceptor(TimeProvider time, CurrentUser currentUser) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    public void Stamp(DbContext context)
    {
        var now = time.GetUtcNow();

        foreach (var entry in context.ChangeTracker.Entries<Entity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreatedAt = now;
                    entry.Entity.Version = 1;
                    break;
                case EntityState.Deleted:
                    entry.State = EntityState.Modified;
                    entry.Entity.DeletedAt = now;
                    entry.Entity.Version++;
                    break;
                case EntityState.Modified:
                    entry.Entity.Version++;
                    break;
                default:
                    continue;
            }

            entry.Entity.UpdatedAt = now;
            entry.Entity.UpdatedBy = currentUser.UserId;
        }
    }
}
