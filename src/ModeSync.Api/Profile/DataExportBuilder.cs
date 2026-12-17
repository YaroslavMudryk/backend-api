using System.Collections;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Money;
using ModeSync.Api.Shopping;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Profile;

/// <summary>
/// Архів даних користувача: по файлу на модуль (<c>tasks.json</c> або <c>tasks.csv</c>). Спільні дані локацій — лише ті,
/// що він бачить у застосунку: фільтр локацій контексту плюс правила видимості справ, списків і витрат.
/// </summary>
public sealed class DataExportBuilder(ModeSyncDbContext db, CurrentUser currentUser) : IDataExportBuilder
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    public async Task<byte[]> BuildAsync(Guid userId, bool csv, CancellationToken ct)
    {
        var locations = await db.LocationMembers.Where(m => m.UserId == userId).Select(m => m.LocationId).ToListAsync(ct);
        // Фільтр локацій DbContext читає поточного користувача: збираємо від його імені.
        (currentUser.UserId, currentUser.LocationIds) = (userId, locations);
        var q = db.ChangeTracker.QueryTrackingBehavior;
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        try
        {
            var recipes = await db.Recipes.Include(r => r.Ingredients).ToListAsync(ct);
            var debts = await db.Debts.Include(d => d.Payments).Where(d => d.UserId == userId).ToListAsync(ct);
            var lists = await db.ShoppingLists.Where(ShoppingEndpoints.VisibleTo(userId)).ToListAsync(ct);
            var listIds = lists.Select(l => l.Id).ToList();
            var tasks = await db.Tasks.Where(TaskEndpoints.VisibleTo(userId)).ToListAsync(ct);
            var taskIds = tasks.Select(t => t.Id).ToList();
            var tables = new Dictionary<string, IEnumerable>
            {
                ["profile"] = await db.Users.Where(u => u.Id == userId).ToListAsync(ct),
                ["notification_settings"] = await db.UserNotificationSettings.Where(s => s.UserId == userId).ToListAsync(ct),
                ["notification_preferences"] = await db.NotificationPreferences.Where(p => p.UserId == userId).ToListAsync(ct),
                ["locations"] = await db.LocationMembers.Where(m => m.UserId == userId)
                    .Select(m => new { m.LocationId, m.Location.Name, m.Location.Address, m.Role, m.JoinedAt, m.IsPinned, m.Color, m.Icon }).ToListAsync(ct),
                ["aliases"] = await db.MemberAliases.Where(a => a.OwnerUserId == userId).ToListAsync(ct),
                ["tasks"] = tasks,
                ["task_steps"] = await db.TaskSteps.Where(s => taskIds.Contains(s.TaskId)).ToListAsync(ct),
                ["shopping_lists"] = lists,
                ["shopping_items"] = await db.ShoppingItems.Where(i => listIds.Contains(i.ListId)).ToListAsync(ct),
                ["recipes"] = recipes,
                ["recipe_ingredients"] = recipes.SelectMany(r => r.Ingredients).ToList(),
                ["expenses"] = await db.Expenses.Where(ExpenseEndpoints.VisibleTo(userId, locations)).ToListAsync(ct),
                ["expense_categories"] = await db.ExpenseCategories.Where(c => c.UserId == userId || (c.LocationId != null && locations.Contains(c.LocationId.Value))).ToListAsync(ct),
                ["budgets"] = await db.ExpenseBudgets.Where(b => b.UserId == userId || (b.LocationId != null && locations.Contains(b.LocationId.Value))).ToListAsync(ct),
                ["contacts"] = await db.Contacts.Where(c => c.UserId == userId).ToListAsync(ct),
                ["debts"] = debts,
                ["debt_payments"] = debts.SelectMany(d => d.Payments).ToList(),
                ["events"] = await db.Events.Where(e => e.UserId == userId || (e.LocationId != null && locations.Contains(e.LocationId.Value))).ToListAsync(ct),
                ["reminders"] = await db.Reminders.Where(r => r.UserId == userId).ToListAsync(ct),
            };

            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, rows) in tables)
                {
                    var data = rows.Cast<object>().Select(Row).ToList();
                    var entry = zip.CreateEntry(name + (csv ? ".csv" : ".json"), CompressionLevel.Optimal);
                    await using var stream = await entry.OpenAsync(ct);
                    var bytes = csv ? Encoding.UTF8.GetBytes(Csv(data)) : JsonSerializer.SerializeToUtf8Bytes(data, Json);
                    await stream.WriteAsync(bytes, ct);
                }
            }

            return buffer.ToArray();
        }
        finally
        {
            db.ChangeTracker.QueryTrackingBehavior = q;
        }
    }

    /// <summary>Лише прості властивості (без навігацій): так JSON і CSV мають однакові колонки.</summary>
    private static Dictionary<string, object?> Row(object entity) => entity.GetType()
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetIndexParameters().Length == 0 && Simple(p.PropertyType))
        .ToDictionary(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name), p => p.GetValue(entity));

    private static bool Simple(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset)
            || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan)
            || (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) && Simple(t.GetGenericArguments()[0]));
    }

    private static string Csv(List<Dictionary<string, object?>> rows)
    {
        if (rows.Count == 0)
        {
            return "";
        }

        static string Cell(object? value)
        {
            var text = value switch
            {
                null => "",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                IEnumerable e and not string => string.Join(';', e.Cast<object>()),
                _ => value.ToString() ?? "",
            };
            return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? '"' + text.Replace("\"", "\"\"", StringComparison.Ordinal) + '"' : text;
        }

        var sb = new StringBuilder().AppendJoin(',', rows[0].Keys).Append("\r\n");
        foreach (var row in rows)
        {
            sb.AppendJoin(',', row.Values.Select(Cell)).Append("\r\n");
        }

        return sb.ToString();
    }
}
