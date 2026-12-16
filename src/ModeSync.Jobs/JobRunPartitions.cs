using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>Денні партиції таблиць журналу задач: <c>job_runs_p20261216</c> тощо.</summary>
public static class JobRunPartitions
{
    private static readonly string[] Tables = ["job_runs", "job_run_log_entries"];

    /// <summary>Створює партиції на <paramref name="days"/> днів від <paramref name="from"/>, якщо їх ще немає.</summary>
    // ponytail: якщо DEFAULT уже має рядки цього дня, CREATE впаде; партиції створюються наперед
    // (старт API і щоденна задача на 4 дні), тож рядки в DEFAULT потрапляють лише після кількох днів простою.
    public static async Task EnsureAsync(ModeSyncDbContext db, DateOnly from, int days, CancellationToken cancellationToken)
    {
        foreach (var table in Tables)
        {
            for (var day = from; day < from.AddDays(days); day = day.AddDays(1))
            {
                // Назви з констант, межі — відформатовані дати: інʼєкції немає.
#pragma warning disable EF1002, EF1003
                await db.Database.ExecuteSqlRawAsync(
                    $"CREATE TABLE IF NOT EXISTS {table}_p{day:yyyyMMdd} PARTITION OF {table} " +
                    $"FOR VALUES FROM ('{Bound(day)}') TO ('{Bound(day.AddDays(1))}')",
                    cancellationToken);
#pragma warning restore EF1002, EF1003
            }
        }
    }

    /// <summary>Видаляє денні партиції, старші за <paramref name="cutoff"/>. Повертає кількість.</summary>
    public static async Task<int> DropOlderThanAsync(ModeSyncDbContext db, DateOnly cutoff, CancellationToken cancellationToken)
    {
        var dropped = 0;
        foreach (var table in Tables)
        {
            var partitions = await db.Database.SqlQuery<string>($"""
                SELECT c.relname AS "Value"
                FROM pg_inherits i
                JOIN pg_class c ON c.oid = i.inhrelid
                JOIN pg_class p ON p.oid = i.inhparent
                WHERE p.relname = {table}
                """).ToListAsync(cancellationToken);

            foreach (var name in partitions)
            {
                if (DateOnly.TryParseExact(name[(table.Length + 2)..], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && name.StartsWith(table + "_p", StringComparison.Ordinal)
                    && day < cutoff)
                {
#pragma warning disable EF1002, EF1003
                    await db.Database.ExecuteSqlRawAsync($"DROP TABLE {name}", cancellationToken);
#pragma warning restore EF1002, EF1003
                    dropped++;
                }
            }
        }

        return dropped;
    }

    private static string Bound(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 00:00:00+00";
}
