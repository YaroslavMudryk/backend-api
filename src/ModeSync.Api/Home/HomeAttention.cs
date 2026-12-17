using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Calendar;
using ModeSync.Api.Money;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Power;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Home;

/// <summary>Елемент хронології дня: подія, справа з часом або вікно відключення.</summary>
public sealed record TimelineItem(string Kind, Guid? Id, string? Title, Guid? LocationId, DateTimeOffset StartsAt, DateTimeOffset? EndsAt);

/// <summary>Блок «Потребує уваги» (P4 спільне, P5 фінанси) і хронологія дня для <c>GET /home</c>.</summary>
public static class HomeAttention
{
    private static readonly TimeSpan DebtSoon = TimeSpan.FromDays(3);

    public static async Task<List<HomeItem>> AttentionAsync(ModeSyncDbContext db, CurrentUser me, List<Guid> locations, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var now = time.GetUtcNow();
        var zone = LocalTime.Zone(await db.Users.Where(u => u.Id == userId).Select(u => u.Timezone).SingleAsync(ct));
        var today = LocalTime.Today(now, zone);
        var endOfToday = LocalTime.ToUtc(today.AddDays(1), TimeOnly.MinValue, zone);
        var endOfTomorrow = LocalTime.ToUtc(today.AddDays(2), TimeOnly.MinValue, zone);
        var items = new List<HomeItem>();
        void Add(string kind, string priority, string reason, int group, Guid? location, Guid target, string? title, DateTimeOffset? at) =>
            items.Add(new(kind, location, priority, reason, group * 10_000_000_000_000L + (at?.ToUnixTimeSeconds() ?? 9_999_999_999L), title, at, target));

        // P4: голосування, що закриваються сьогодні, де я не голосував.
        var polls = await db.Polls.AsNoTracking()
            .Where(p => locations.Contains(p.LocationId) && p.Status == PollStatus.Open && p.ClosesAt != null && p.ClosesAt < endOfToday)
            .Where(p => !db.PollVotes.Any(v => v.PollId == p.Id && v.UserId == userId))
            .Select(p => new { p.Id, p.LocationId, p.Question, p.ClosesAt }).ToListAsync(ct);
        polls.ForEach(p => Add("POLL", "P4", "poll_closes_today", 0, p.LocationId, p.Id, p.Question, p.ClosesAt));

        // P4: непрочитані важливі й закріплені оголошення.
        var announcements = await db.Announcements.AsNoTracking()
            .Where(a => locations.Contains(a.LocationId) && (a.IsImportant || a.IsPinned) && (a.ExpiresAt == null || a.ExpiresAt > now) && a.AuthorId != userId)
            .Where(a => !db.AnnouncementReads.Any(r => r.AnnouncementId == a.Id && r.UserId == userId))
            .Select(a => new { a.Id, a.LocationId, a.Title, a.IsImportant, a.CreatedAt }).ToListAsync(ct);
        announcements.ForEach(a => Add("ANNOUNCEMENT", "P4", a.IsImportant ? "important_announcement" : "pinned_announcement", 1, a.LocationId, a.Id, a.Title, a.CreatedAt));

        // P4: активні списки покупок на сьогодні-завтра або призначені мені.
        var lists = await db.ShoppingLists.AsNoTracking()
            .Where(l => locations.Contains(l.LocationId) && l.Status == ShoppingListStatus.Active)
            .Where(l => (l.DueAt != null && l.DueAt < endOfTomorrow) || (l.AssigneeMode == AssigneeMode.Users && l.AssigneeUserIds.Contains(userId)))
            .Select(l => new { l.Id, l.LocationId, l.Title, l.DueAt }).ToListAsync(ct);
        lists.ForEach(l => Add("SHOPPING", "P4", l.DueAt is null ? "shopping_assigned" : "shopping_soon", 2, l.LocationId, l.Id, l.Title, l.DueAt));

        // P5: мої борги з терміном ≤ 3 днів чи прострочені; погашення, що чекають мого підтвердження.
        foreach (var (debt, contact) in await DebtEndpoints.OpenFor(db, userId, ct))
        {
            var creditor = debt.Direction == DebtDirection.OwesMe ? debt.UserId : contact.LinkedUserId;
            if (creditor == userId && debt.Payments.Any(p => p.ConfirmationStatus == PaymentConfirmation.Pending))
            {
                Add("DEBT", "P5", "repayment_to_confirm", 3, debt.LocationId, debt.Id, debt.Description ?? contact.Name, null);
            }
            else if (debt.DueAt is { } due && due - now <= DebtSoon)
            {
                Add("DEBT", "P5", due < now ? "debt_overdue" : "debt_due_soon", 4, debt.LocationId, debt.Id, debt.Description ?? contact.Name, due);
            }
        }

        // P5: бюджети від порогу попередження.
        foreach (var b in await ExpenseEndpoints.Budgets(db, me, time, ct))
        {
            if (b.Percent >= b.WarnAtPercent)
            {
                var name = await db.ExpenseCategories.Where(c => c.Id == b.CategoryId).Select(c => c.Name).SingleAsync(ct);
                Add("BUDGET", "P5", b.Percent >= 100 ? "budget_exceeded" : "budget_warning", 5, b.LocationId, b.Id, $"{name} · {b.Percent}%", null);
            }
        }

        return [.. items.OrderBy(i => i.SortKey)];
    }

    /// <summary>Події й справи з часом на сьогодні та вікна відключень відстежуваних локацій.</summary>
    public static async Task<List<TimelineItem>> TimelineAsync(
        ModeSyncDbContext db, CurrentUser me, IEnumerable<TaskResponse> tasks, IEnumerable<(Location Location, PowerScheduleDay? Today)> power, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var items = new List<TimelineItem>();
        var today = LocalTime.Today(now, LocalTime.Zone(await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Timezone).SingleAsync(ct)));
        var events = await CalendarEndpoints.View(today, today, null, "events", null, db, me, time, ct);
        items.AddRange(events.Where(e => !e.AllDay).Select(e => new TimelineItem("EVENT", e.Id, e.Title, e.LocationId, e.StartsAt, e.EndsAt)));
        items.AddRange(tasks.Where(t => t is { DueHasTime: true, DueAt: not null }).Select(t => new TimelineItem("TASK", t.Id, t.Title, t.LocationId, t.DueAt!.Value, null)));
        foreach (var (l, day) in power)
        {
            if (day is null)
            {
                continue;
            }

            var zone = LocalTime.Zone(l.TimeZone);
            DateTimeOffset At(int minute) => LocalTime.ToUtc(day.Date.AddDays(minute / 1440), TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(minute % 1440)), zone);
            items.AddRange(day.Intervals.Select(i => new TimelineItem(i.Kind == OutageKind.Definite ? "OUTAGE" : "OUTAGE_POSSIBLE", null, null, l.Id, At(i.Start), At(i.End))));
        }

        return [.. items.OrderBy(i => i.StartsAt)];
    }
}
