using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace ModeSync.Infrastructure.Persistence;

public static class DatabaseMigrator
{
    // Довільне сталe число для pg_advisory_lock: «міграції ModeSync».
    private const long LockId = 0x4D6F646553796E63;

    /// <summary>
    /// Застосовує міграції під advisory lock PostgreSQL, щоб кілька інстансів API, що стартують разом,
    /// не виконували ту саму міграцію двічі.
    /// </summary>
    public static async Task MigrateWithLockAsync(this ModeSyncDbContext db, CancellationToken cancellationToken = default)
    {
        // Лок живе в самій БД, тож спершу її треба мати (інший інстанс міг створити її паралельно).
        var creator = db.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(cancellationToken))
        {
            try
            {
                await creator.CreateAsync(cancellationToken);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DuplicateDatabase)
            {
            }
        }

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({LockId})", cancellationToken);
            await db.Database.MigrateAsync(cancellationToken);
        }
        finally
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({LockId})", CancellationToken.None);
            await db.Database.CloseConnectionAsync();
        }
    }
}
