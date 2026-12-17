using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Money;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Jobs;

namespace ModeSync.Api.Money;

/// <summary>
/// Щогодини створює чергові повторення регулярних витрат (<c>recurrence_rule</c>), дата яких настала за часовим поясом
/// автора: копія з тими самими сумою, категорією й розподілом і посиланням на шаблон. Унікальний індекс (шаблон, дата)
/// не дає створити повторення двічі.
/// </summary>
public sealed class RecurringExpenseJob(ModeSyncDbContext db, CurrentUser me, TimeProvider time) : TrackedJob
{
    /// <summary>За один запуск не більше стільки повторень одного шаблону (після довгого простою решта — наступного разу).</summary>
    private const int MaxPerRun = 31;

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var templates = await db.Expenses.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AsNoTracking().Include(e => e.Shares)
            .Where(e => e.RecurrenceRule != null && e.TemplateId == null).ToListAsync(ct);
        var created = 0;
        foreach (var t in templates)
        {
            var rule = Recurrence.Parse(t.RecurrenceRule, out _);
            var zone = LocalTime.Zone(await db.Users.Where(u => u.Id == t.UserId).Select(u => u.Timezone).SingleAsync(ct));
            var today = LocalTime.Today(time.GetUtcNow(), zone);
            var last = await db.Expenses.Where(e => e.TemplateId == t.Id).MaxAsync(e => (DateOnly?)e.SpentAt, ct) ?? t.SpentAt;
            me.UserId = t.UserId;
            me.LocationIds = await db.LocationMembers.Where(m => m.UserId == t.UserId).Select(m => m.LocationId).ToListAsync(ct);
            for (var (n, next) = (0, rule?.Next(t.SpentAt, last)); n < MaxPerRun && next is { } date && date <= today; n++, next = rule!.Next(t.SpentAt, date))
            {
                if (t.LocationId is { } l && !me.LocationIds.Contains(l))
                {
                    break;
                }

                var mode = t.SplitMode == SplitMode.Percent ? SplitMode.CustomAmounts : t.SplitMode;
                var request = new ExpenseRequest(
                    t.Amount, t.Currency, date, t.Description, t.CategoryId, t.LocationId, t.PaidBy,
                    SplitMode: mode,
                    UserIds: mode == SplitMode.EqualSelected ? [.. t.Shares.Select(s => s.UserId)] : null,
                    Shares: mode == SplitMode.CustomAmounts ? t.Shares.ToDictionary(s => s.UserId, s => s.Amount) : null);
                try
                {
                    await ExpenseEndpoints.CreateAsync(request, db, me, time, ct, templateId: t.Id);
                    created++;
                }
                catch (Exception ex) when (ex is DbUpdateException or AppException)
                {
                    // Уже створено іншим запуском або розподіл більше не можливий (учасник вийшов): пропускаємо.
                    db.ChangeTracker.Clear();
                    break;
                }
            }
        }

        run.Metric("expenses_created", created);
        run.Summary = $"{created} recurring expenses created";
    }
}
