using System.Globalization;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Domain.Calendar;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Reminders;

namespace ModeSync.Api.Calendar;

/// <param name="Preset">Готовий варіант; <c>CUSTOM</c> — з <paramref name="OffsetMinutes"/>.</param>
/// <param name="RemindAt">Точний час замість зсуву («у п'ятницю о 18:00»).</param>
public sealed record ReminderSpec(ReminderPreset? Preset = null, int? OffsetMinutes = null, DateTimeOffset? RemindAt = null, bool? AllowInQuietHours = null);

public sealed record EventRequest(
    string? Title = null,
    string? Description = null,
    DateTimeOffset? StartsAt = null,
    DateTimeOffset? EndsAt = null,
    bool? AllDay = null,
    string? RecurrenceRule = null,
    Guid? LocationId = null,
    string? Category = null,
    string? Color = null,
    Guid? RecipeId = null,
    IReadOnlyList<ReminderSpec>? Reminders = null);

public sealed record ReminderResponse(
    Guid Id, ReminderTarget TargetType, Guid? TargetId, string? Title, DateTimeOffset? RemindAt, int? OffsetMinutes, ReminderPreset? OffsetPreset,
    DateTimeOffset? OccursAt, ReminderStatus Status, bool AllowInQuietHours, DateTimeOffset? SentAt, IReadOnlyList<string> Channels,
    ReminderTrigger TriggerType, string? Condition)
{
    public static ReminderResponse From(Reminder r) => new(
        r.Id, r.TargetType, r.TargetId, r.Title, r.RemindAt, r.OffsetMinutes, r.OffsetPreset, r.OccursAt, r.Status, r.AllowInQuietHours, r.SentAt, r.Channels,
        r.TriggerType, r.Condition);
}

public sealed record EventResponse(
    Guid Id, Guid UserId, string Title, string? Description, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool AllDay, string? RecurrenceRule,
    Guid? LocationId, string? Category, string? Color, Guid? RecipeId, IReadOnlyList<ReminderResponse> Reminders, DateTimeOffset CreatedAt, long Version);

public sealed record ReminderRequest(
    ReminderTarget? TargetType = null,
    Guid? TargetId = null,
    string? Title = null,
    ReminderPreset? Preset = null,
    int? OffsetMinutes = null,
    DateTimeOffset? RemindAt = null,
    bool? AllowInQuietHours = null,
    IReadOnlyList<string>? Channels = null,
    DateTimeOffset? SnoozeUntil = null,
    ReminderStatus? Status = null,
    ReminderTrigger? TriggerType = null,
    string? Condition = null);

/// <param name="AllDayTime">Час (<c>HH:mm</c>), від якого рахуються нагадування про події на весь день.</param>
public sealed record ReminderDefaults(IReadOnlyList<int>? Events = null, IReadOnlyList<int>? Tasks = null, IReadOnlyList<int>? Debts = null, string? AllDayTime = null);

/// <param name="Kind"><c>event</c>, <c>task</c>, <c>debt</c> або <c>shopping</c>.</param>
public sealed record CalendarItem(
    string Kind, Guid Id, string Title, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, bool AllDay, Guid? LocationId, string? Color, string? Category, bool IsRecurring);

/// <summary>
/// Події календаря, нагадування й екран «Календар»: події з розгорнутими повтореннями, справи з терміном (і майбутні
/// дати повторюваних), терміни боргів і списки покупок з датою — кожен шар вмикається окремо.
/// </summary>
public static class CalendarEndpoints
{
    private const int MaxOffsetMinutes = 366 * 1440;

    private static readonly string[] Channels = ["PUSH", "IN_APP", "EMAIL"];

    public static void MapCalendarEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Calendar");
        group.MapGet("/calendar", View);
        group.MapGet("/events", List);
        group.MapPost("/events", Create);
        group.MapGet("/events/{id:guid}", Get);
        group.MapPatch("/events/{id:guid}", Update);
        group.MapDelete("/events/{id:guid}", Delete);
        group.MapGet("/reminders", Reminders);
        group.MapPost("/reminders", CreateReminder);
        group.MapPatch("/reminders/{id:guid}", UpdateReminder);
        group.MapDelete("/reminders/{id:guid}", DeleteReminder);
        group.MapGet("/me/reminder-defaults", Defaults);
        group.MapPatch("/me/reminder-defaults", UpdateDefaults);
    }

    internal static Expression<Func<CalendarEvent, bool>> VisibleTo(CurrentUser me) =>
        e => e.UserId == me.UserId || (e.LocationId != null && me.LocationIds.Contains(e.LocationId.Value));

    internal static async Task<List<CalendarItem>> View(
        DateOnly? from, DateOnly? to, [FromQuery(Name = "location_id")] Guid? locationId, string? layers, bool? mine,
        ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var zone = LocalTime.Zone(await db.Users.Where(u => u.Id == userId).Select(u => u.Timezone).SingleAsync(ct));
        var today = LocalTime.Today(time.GetUtcNow(), zone);
        var start = from ?? new DateOnly(today.Year, today.Month, 1);
        var end = to ?? start.AddMonths(1).AddDays(-1);
        if (end < start || end.DayNumber - start.DayNumber > 92)
        {
            throw LocationAccess.Invalid("to", "range_max_92_days");
        }

        var (fromUtc, toUtc) = (LocalTime.ToUtc(start, TimeOnly.MinValue, zone), LocalTime.ToUtc(end.AddDays(1), TimeOnly.MinValue, zone));
        var shown = (layers ?? "events,tasks,debts,shopping").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var locations = locationId is { } l ? [l] : me.LocationIds.ToList();
        var colors = await db.Locations.AsNoTracking().Where(x => locations.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Color, ct);
        string? ColorOf(Guid? location) => location is { } id ? colors.GetValueOrDefault(id) : null;
        var items = new List<CalendarItem>();

        if (shown.Contains("events"))
        {
            var events = await db.Events.AsNoTracking().Where(VisibleTo(me))
                .Where(e => locationId == null || e.LocationId == locationId)
                .Where(e => mine != true || e.UserId == userId)
                .Where(e => e.StartsAt < toUtc && (e.RecurrenceRule != null || (e.EndsAt ?? e.StartsAt) >= fromUtc)).ToListAsync(ct);
            items.AddRange(events.SelectMany(e => e.Occurrences(fromUtc, toUtc, zone).Select(at => new CalendarItem(
                "event", e.Id, e.Title, at, e.EndsAt is { } ends ? at + (ends - e.StartsAt) : null, e.AllDay, e.LocationId, e.Color ?? ColorOf(e.LocationId), e.Category, e.RecurrenceRule != null))));
        }

        if (shown.Contains("tasks"))
        {
            var tasks = await db.Tasks.AsNoTracking().Where(TaskEndpoints.VisibleTo(userId))
                .Where(t => locations.Contains(t.LocationId) && t.DueAt != null && t.Status != TaskState.Done && t.DueAt < toUtc)
                .Where(t => mine != true || t.CreatedBy == userId || t.Assignees.Any(a => a.UserId == userId))
                .Where(t => t.DueAt >= fromUtc || t.ScheduleType != null).ToListAsync(ct);
            foreach (var t in tasks)
            {
                var due = t.DueAt!.Value;
                var dueDate = LocalTime.DateOf(due, zone);
                var dates = new List<DateOnly> { dueDate };
                if (t.Recurrence() is { } rule)
                {
                    dates.AddRange(rule.NextDates(t.ScheduleStart ?? dueDate, dueDate, 62).Where(d => d <= end));
                }

                items.AddRange(dates.Select(d => LocalTime.ToUtc(d, LocalTime.TimeOf(due, zone), zone)).Where(at => at >= fromUtc && at < toUtc)
                    .Select(at => new CalendarItem("task", t.Id, t.Title, at, null, !t.DueHasTime, t.LocationId, ColorOf(t.LocationId), null, t.ScheduleType != null)));
            }
        }

        if (shown.Contains("debts") && locationId is null)
        {
            var debts = await db.Debts.AsNoTracking()
                .Join(db.Contacts, d => d.ContactId, c => c.Id, (d, c) => new { Debt = d, c.LinkedUserId, c.Name })
                .Where(x => (x.Debt.UserId == userId || x.LinkedUserId == userId) && x.Debt.DueAt >= fromUtc && x.Debt.DueAt < toUtc
                    && (x.Debt.Status == DebtStatus.Open || x.Debt.Status == DebtStatus.PartiallyPaid)).ToListAsync(ct);
            items.AddRange(debts.Select(x => new CalendarItem("debt", x.Debt.Id,
                x.Debt.Description ?? $"{x.Debt.RemainingAmount.ToString("0.00", CultureInfo.InvariantCulture)} {x.Debt.Currency}",
                x.Debt.DueAt!.Value, null, false, x.Debt.LocationId, null, null, false)));
        }

        if (shown.Contains("shopping"))
        {
            var lists = await db.ShoppingLists.AsNoTracking().Where(ShoppingEndpoints.VisibleTo(userId))
                .Where(s => locations.Contains(s.LocationId) && s.DueAt >= fromUtc && s.DueAt < toUtc && s.Status != Domain.Shopping.ShoppingListStatus.Completed)
                .Where(s => mine != true || s.CreatedBy == userId || s.AssigneeUserIds.Contains(userId)).ToListAsync(ct);
            items.AddRange(lists.Select(s => new CalendarItem("shopping", s.Id, s.Title, s.DueAt!.Value, null, false, s.LocationId, s.Color ?? ColorOf(s.LocationId), null, false)));
        }

        return [.. items.OrderBy(i => i.StartsAt).ThenBy(i => i.Kind)];
    }

    private static async Task<List<EventResponse>> List(
        DateTimeOffset? from, DateTimeOffset? to, [FromQuery(Name = "location_id")] Guid? locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var events = await db.Events.AsNoTracking().Where(VisibleTo(me))
            .Where(e => locationId == null || e.LocationId == locationId)
            .Where(e => to == null || e.StartsAt < to)
            .Where(e => from == null || e.RecurrenceRule != null || (e.EndsAt ?? e.StartsAt) >= from)
            .OrderBy(e => e.StartsAt).Take(500).ToListAsync(ct);
        return await ResponsesAsync(db, me, events, ct);
    }

    internal static async Task<IResult> Create(EventRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        if (request.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, LocationRole.Member, ct);
        }

        var e = new CalendarEvent { UserId = userId, Title = "", LocationId = request.LocationId };
        Apply(e, request, create: true);
        db.Events.Add(e);
        var specs = request.Reminders ?? (await db.Users.Where(u => u.Id == userId).Select(u => u.DefaultEventReminders).SingleAsync(ct)).Select(m => new ReminderSpec(OffsetMinutes: m)).ToList();
        AddReminders(db, userId, e.Id, specs);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/events/{e.Id}", (await ResponsesAsync(db, me, [e], ct))[0]);
    }

    private static async Task<EventResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        (await ResponsesAsync(db, me, [await LoadAsync(db, me, id, write: false, ct)], ct))[0];

    /// <summary>
    /// Зміна часу перераховує нагадування з відносним зсувом; <c>reminders</c> замінює мої нагадування про подію.
    /// Для повторюваної: <c>scope=THIS</c> змінює лише повторення <c>occurrence</c> (воно стає окремою подією),
    /// <c>THIS_AND_FOLLOWING</c> — його й наступні (серія ділиться на дві), <c>ALL</c> (типово) — усю серію.
    /// </summary>
    private static async Task<EventResponse> Update(
        Guid id, EventRequest request, string? scope, DateTimeOffset? occurrence, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var e = await LoadAsync(db, me, id, write: request.Reminders is null || request with { Reminders = null } != new EventRequest(), ct);
        if (await SplitAsync(db, me, e, scope, occurrence, delete: false, ct) is { } part)
        {
            Apply(part, scope == "THIS" ? request with { RecurrenceRule = null } : request, create: false);
            await db.SaveChangesAsync(ct);
            await ChangedAsync(db, part, "@notify.event_changed", me, time, ct);
            return (await ResponsesAsync(db, me, [part], ct))[0];
        }

        var before = (e.Title, e.StartsAt, e.EndsAt, e.AllDay);
        if (request with { Reminders = null } != new EventRequest())
        {
            Apply(e, request, create: false);
        }

        if (request.Reminders is not null)
        {
            db.Reminders.RemoveRange(await db.Reminders.Where(r => r.UserId == userId && r.TargetType == ReminderTarget.Event && r.TargetId == id).ToListAsync(ct));
            AddReminders(db, userId, id, request.Reminders);
        }

        await db.SaveChangesAsync(ct);
        if (before != (e.Title, e.StartsAt, e.EndsAt, e.AllDay))
        {
            await ChangedAsync(db, e, "@notify.event_changed", me, time, ct);
        }

        return (await ResponsesAsync(db, me, [e], ct))[0];
    }

    /// <summary><c>scope</c> і <c>occurrence</c> — як у зміні: видалити лише це повторення, його й наступні або всю серію.</summary>
    private static async Task<IResult> Delete(Guid id, string? scope, DateTimeOffset? occurrence, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var e = await LoadAsync(db, me, id, write: true, ct);
        if (await SplitAsync(db, me, e, scope, occurrence, delete: true, ct) is not null || db.Entry(e).State == EntityState.Modified)
        {
            await db.SaveChangesAsync(ct);
            await ChangedAsync(db, e, "@notify.event_changed", me, time, ct);
            return Results.NoContent();
        }

        db.Events.Remove(e);
        await db.SaveChangesAsync(ct);
        await ChangedAsync(db, e, "@notify.event_cancelled", me, time, ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Відокремлює частину серії: для <c>THIS</c> повторення вилучається з серії, для <c>THIS_AND_FOLLOWING</c> серія
    /// закінчується напередодні. Повертає нову подію з тими самими полями й копіями нагадувань (або <c>null</c> при
    /// видаленні та для <c>ALL</c>, для першого повторення серії чи разової події — тоді змінюється вся подія).
    /// </summary>
    private static async Task<CalendarEvent?> SplitAsync(
        ModeSyncDbContext db, CurrentUser me, CalendarEvent e, string? scope, DateTimeOffset? occurrence, bool delete, CancellationToken ct)
    {
        if (scope is null or "ALL" || e.RecurrenceRule is null)
        {
            return scope is null or "ALL" or "THIS" or "THIS_AND_FOLLOWING" ? null : throw LocationAccess.Invalid("scope", "this_this_and_following_or_all");
        }

        if (scope is not ("THIS" or "THIS_AND_FOLLOWING"))
        {
            throw LocationAccess.Invalid("scope", "this_this_and_following_or_all");
        }

        var at = occurrence ?? throw LocationAccess.Invalid("occurrence", "required");
        var zone = LocalTime.Zone(await db.Users.Where(u => u.Id == me.UserId).Select(u => u.Timezone).SingleAsync(ct));
        if (!e.Occurrences(at, at.AddSeconds(1), zone).Contains(at))
        {
            throw LocationAccess.Invalid("occurrence", "not_an_occurrence");
        }

        var date = LocalTime.DateOf(at, zone);
        var first = date == LocalTime.DateOf(e.StartsAt, zone);
        if (scope == "THIS_AND_FOLLOWING" && first)
        {
            return null;
        }

        var rule = Recurrence.Parse(e.RecurrenceRule, out _)!;
        if (scope == "THIS")
        {
            e.ExceptionDates = [.. e.ExceptionDates, date];
        }
        else
        {
            e.RecurrenceRule = (rule with { Until = date.AddDays(-1) }).ToRRule();
        }

        if (delete)
        {
            return null;
        }

        var part = new CalendarEvent
        {
            UserId = e.UserId,
            Title = e.Title,
            Description = e.Description,
            RecipeId = e.RecipeId,
            StartsAt = at,
            EndsAt = e.EndsAt is { } end ? at + (end - e.StartsAt) : null,
            AllDay = e.AllDay,
            RecurrenceRule = scope == "THIS" ? null : rule.ToRRule(),
            ExceptionDates = scope == "THIS" ? [] : [.. e.ExceptionDates.Where(d => d > date)],
            LocationId = e.LocationId,
            Category = e.Category,
            Color = e.Color,
        };
        db.Events.Add(part);
        foreach (var r in await db.Reminders.AsNoTracking().Where(r => r.TargetType == ReminderTarget.Event && r.TargetId == e.Id && r.OffsetMinutes != null).ToListAsync(ct))
        {
            db.Reminders.Add(new Reminder
            {
                UserId = r.UserId,
                TargetType = ReminderTarget.Event,
                TargetId = part.Id,
                OffsetMinutes = r.OffsetMinutes,
                OffsetPreset = r.OffsetPreset,
                Channels = r.Channels,
                AllowInQuietHours = r.AllowInQuietHours,
            });
        }

        return part;
    }

    /// <summary><c>event.changed</c> учасникам локації події (особисті події без локації не сповіщають).</summary>
    private static async Task ChangedAsync(ModeSyncDbContext db, CalendarEvent e, string title, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        if (e.LocationId is not { } location)
        {
            return;
        }

        var draft = new NotificationDraft("event.changed", title, await ModuleNotifications.NameAsync(db, me.UserId, ct), "event", e.Id, $"event.changed:{e.Id}", Args: [e.Title]);
        await ModuleNotifications.SendAsync(db, draft, await ModuleNotifications.MembersAsync(db, location, ct), location, me.UserId, time.GetUtcNow(), ct);
    }

    private static async Task<CalendarEvent> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, bool write, CancellationToken ct)
    {
        var e = await db.Events.Where(VisibleTo(me)).SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "event_not_found");
        if (write && e.UserId != me.UserId)
        {
            await LocationAccess.RequireAsync(db, me, e.LocationId ?? throw new AppException(ErrorKind.Forbidden, "event_owner_only"), LocationRole.Editor, ct);
        }

        return e;
    }

    private static void Apply(CalendarEvent e, EventRequest r, bool create)
    {
        e.Title = create || r.Title is not null ? LocationAccess.Name(r.Title, CalendarEvent.TitleMaxLength) : e.Title;
        e.Description = r.Description is null ? e.Description : LocationAccess.Optional(r.Description, 4000, "description");
        e.StartsAt = r.StartsAt ?? (create ? throw LocationAccess.Invalid("starts_at", "required") : e.StartsAt);
        e.EndsAt = r.EndsAt ?? e.EndsAt;
        e.AllDay = r.AllDay ?? e.AllDay;
        e.Category = r.Category is null ? e.Category : LocationAccess.Optional(r.Category, 40, "category");
        e.Color = r.Color is null ? e.Color : LocationAccess.Color(r.Color);
        e.RecipeId = r.RecipeId ?? e.RecipeId;
        if (r.RecurrenceRule is not null)
        {
            e.RecurrenceRule = r.RecurrenceRule.Length == 0 ? null
                : Recurrence.Parse(r.RecurrenceRule, out var error) is { } rule ? rule.ToRRule() : throw LocationAccess.Invalid("recurrence_rule", error ?? "unsupported");
        }

        if (e.EndsAt < e.StartsAt)
        {
            throw LocationAccess.Invalid("ends_at", "before_starts_at");
        }
    }

    private static void AddReminders(ModeSyncDbContext db, Guid userId, Guid eventId, IEnumerable<ReminderSpec> specs)
    {
        foreach (var spec in specs)
        {
            var reminder = new Reminder { UserId = userId, TargetType = ReminderTarget.Event, TargetId = eventId, Channels = ["PUSH", "IN_APP"] };
            SetTime(reminder, spec.Preset, spec.OffsetMinutes, spec.RemindAt);
            reminder.AllowInQuietHours = spec.AllowInQuietHours ?? false;
            db.Reminders.Add(reminder);
        }
    }

    /// <summary>Зсув (готовий чи власний) або точний час; сам час рахує перехоплювач збереження.</summary>
    private static void SetTime(Reminder r, ReminderPreset? preset, int? minutes, DateTimeOffset? at)
    {
        if (at is { } exact)
        {
            (r.RemindAt, r.OffsetMinutes, r.OffsetPreset, r.Status) = (exact, null, null, ReminderStatus.Pending);
            return;
        }

        var offset = Reminder.Minutes(preset ?? ReminderPreset.Custom, minutes);
        if (offset is < 0 or > MaxOffsetMinutes || (preset is null or ReminderPreset.Custom && minutes is null))
        {
            throw LocationAccess.Invalid("offset_minutes", "range_0_527040");
        }

        (r.OffsetMinutes, r.OffsetPreset) = (offset, preset ?? Reminder.PresetOf(offset));
    }

    private static async Task<List<EventResponse>> ResponsesAsync(ModeSyncDbContext db, CurrentUser me, List<CalendarEvent> events, CancellationToken ct)
    {
        var ids = events.Select(e => (Guid?)e.Id).ToList();
        var reminders = await db.Reminders.AsNoTracking()
            .Where(r => r.UserId == me.UserId && r.TargetType == ReminderTarget.Event && ids.Contains(r.TargetId)).OrderBy(r => r.RemindAt).ToListAsync(ct);
        return [.. events.Select(e => new EventResponse(
            e.Id, e.UserId, e.Title, e.Description, e.StartsAt, e.EndsAt, e.AllDay, e.RecurrenceRule, e.LocationId, e.Category, e.Color, e.RecipeId,
            [.. reminders.Where(r => r.TargetId == e.Id).Select(ReminderResponse.From)], e.CreatedAt, e.Version))];
    }

    private static async Task<List<ReminderResponse>> Reminders(string? status, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var state = LocationAccess.Code<ReminderStatus>(status, "status");
        return [.. (await db.Reminders.AsNoTracking().Where(r => r.UserId == me.UserId)
            .Where(r => state == null ? r.Status == ReminderStatus.Pending || r.Status == ReminderStatus.Snoozed : r.Status == state)
            .OrderBy(r => r.RemindAt).Take(500).ToListAsync(ct)).Select(ReminderResponse.From)];
    }

    private static async Task<IResult> CreateReminder(ReminderRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var type = request.TargetType ?? ReminderTarget.None;
        if (type != ReminderTarget.None && !await TargetVisibleAsync(db, me, type, request.TargetId ?? throw LocationAccess.Invalid("target_id", "required"), ct))
        {
            throw LocationAccess.Invalid("target_id", "not_found");
        }

        var condition = request.TriggerType == ReminderTrigger.Condition ? ConditionOf(request.Condition, me) : null;
        if (type == ReminderTarget.None && request.RemindAt is null && condition is null)
        {
            throw LocationAccess.Invalid("remind_at", "required");
        }

        var reminder = new Reminder
        {
            UserId = me.UserId!.Value,
            TargetType = type,
            TargetId = type == ReminderTarget.None ? null : request.TargetId,
            Title = request.Title is null ? null : LocationAccess.Optional(request.Title, Reminder.TitleMaxLength, "title"),
            AllowInQuietHours = request.AllowInQuietHours ?? false,
            Channels = ChannelsOf(request.Channels) ?? ["PUSH", "IN_APP"],
            TriggerType = condition is null ? ReminderTrigger.Time : ReminderTrigger.Condition,
            Condition = condition,
        };
        if (condition is null)
        {
            SetTime(reminder, request.Preset, request.OffsetMinutes, request.RemindAt);
        }

        db.Reminders.Add(reminder);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/reminders/{reminder.Id}", ReminderResponse.From(reminder));
    }

    /// <summary><c>power_state=ON@{location}</c> тощо; локація — одна з моїх.</summary>
    private static string ConditionOf(string? condition, CurrentUser me) =>
        condition?.Split('@') is [var kind, var id] && ConditionReminders.Kinds.Contains(kind) && Guid.TryParse(id, out var location) && me.LocationIds.Contains(location)
            ? $"{kind}@{location}"
            : throw LocationAccess.Invalid("condition", "power_state_or_alert_at_my_location");

    /// <summary>Відкласти (<c>snooze_until</c>), позначити виконаним / відхиленим або змінити час.</summary>
    private static async Task<ReminderResponse> UpdateReminder(Guid id, ReminderRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var reminder = await db.Reminders.SingleOrDefaultAsync(r => r.Id == id && r.UserId == me.UserId, ct) ?? throw new AppException(ErrorKind.NotFound, "reminder_not_found");
        if (request.Preset is not null || request.OffsetMinutes is not null || request.RemindAt is not null)
        {
            if (reminder.TargetType == ReminderTarget.None && request.RemindAt is null)
            {
                throw LocationAccess.Invalid("remind_at", "required");
            }

            SetTime(reminder, request.Preset, request.OffsetMinutes, request.RemindAt);
        }

        if (request.SnoozeUntil is { } until)
        {
            (reminder.Status, reminder.SnoozedUntil, reminder.RemindAt) = until > time.GetUtcNow()
                ? (ReminderStatus.Snoozed, until, until) : throw LocationAccess.Invalid("snooze_until", "in_past");
        }

        reminder.Status = request.Status is ReminderStatus.Dismissed or ReminderStatus.Done ? request.Status.Value
            : request.Status is null ? reminder.Status : throw LocationAccess.Invalid("status", "dismissed_or_done");
        reminder.Title = request.Title is null ? reminder.Title : LocationAccess.Optional(request.Title, Reminder.TitleMaxLength, "title");
        reminder.AllowInQuietHours = request.AllowInQuietHours ?? reminder.AllowInQuietHours;
        reminder.Channels = ChannelsOf(request.Channels) ?? reminder.Channels;
        await db.SaveChangesAsync(ct);
        return ReminderResponse.From(reminder);
    }

    private static async Task<IResult> DeleteReminder(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        db.Reminders.Remove(await db.Reminders.SingleOrDefaultAsync(r => r.Id == id && r.UserId == me.UserId, ct) ?? throw new AppException(ErrorKind.NotFound, "reminder_not_found"));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<bool> TargetVisibleAsync(ModeSyncDbContext db, CurrentUser me, ReminderTarget type, Guid id, CancellationToken ct) => type switch
    {
        ReminderTarget.Event => await db.Events.Where(VisibleTo(me)).AnyAsync(e => e.Id == id, ct),
        ReminderTarget.Task => await db.Tasks.Where(TaskEndpoints.VisibleTo(me.UserId)).AnyAsync(t => t.Id == id && me.LocationIds.Contains(t.LocationId), ct),
        ReminderTarget.Debt => await db.Debts.Join(db.Contacts, d => d.ContactId, c => c.Id, (d, c) => new { d.Id, d.UserId, c.LinkedUserId })
            .AnyAsync(x => x.Id == id && (x.UserId == me.UserId || x.LinkedUserId == me.UserId), ct),
        _ => false,
    };

    private static List<string>? ChannelsOf(IReadOnlyList<string>? values) => values is null ? null
        : values.Select(v => v.ToUpperInvariant()).Distinct().All(Channels.Contains) ? [.. values.Select(v => v.ToUpperInvariant()).Distinct()]
        : throw LocationAccess.Invalid("channels", "unknown_value");

    private static async Task<ReminderDefaults> Defaults(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == me.UserId).Select(u => new ReminderDefaults(
            u.DefaultEventReminders, u.DefaultTaskReminders, u.DefaultDebtReminders, u.AllDayReminderTime.ToString("HH:mm", CultureInfo.InvariantCulture))).SingleAsync(ct);

    private static async Task<ReminderDefaults> UpdateDefaults(ReminderDefaults request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var user = await db.Users.SingleAsync(u => u.Id == me.UserId, ct);
        List<int>? Minutes(IReadOnlyList<int>? values, string field) => values is null ? null
            : values.Count <= 5 && values.All(v => v is >= 0 and <= MaxOffsetMinutes) ? [.. values.Distinct().Order()] : throw LocationAccess.Invalid(field, "max_5_in_range");
        user.DefaultEventReminders = Minutes(request.Events, "events") ?? user.DefaultEventReminders;
        user.DefaultTaskReminders = Minutes(request.Tasks, "tasks") ?? user.DefaultTaskReminders;
        user.DefaultDebtReminders = Minutes(request.Debts, "debts") ?? user.DefaultDebtReminders;
        if (request.AllDayTime is not null)
        {
            user.AllDayReminderTime = TimeOnly.TryParseExact(request.AllDayTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t : throw LocationAccess.Invalid("all_day_time", "format:HH:mm");
        }

        await db.SaveChangesAsync(ct);
        return await Defaults(db, me, ct);
    }
}
