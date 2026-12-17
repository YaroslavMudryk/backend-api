using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Shopping;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

public sealed record ExpenseRequest(
    decimal? Amount = null,
    string? Currency = null,
    DateOnly? SpentAt = null,
    string? Description = null,
    Guid? CategoryId = null,
    Guid? LocationId = null,
    Guid? PaidBy = null,
    IReadOnlyList<string>? Tags = null,
    string? RecurrenceRule = null,
    SplitMode? SplitMode = null,
    IReadOnlyList<Guid>? UserIds = null,
    IReadOnlyDictionary<Guid, decimal>? Shares = null);

public sealed record ExpenseShareResponse(Guid UserId, decimal Amount, Guid? DebtId);

public sealed record ExpenseResponse(
    Guid Id, Guid UserId, Guid PaidBy, Guid? LocationId, Guid CategoryId, decimal Amount, string Currency, DateOnly SpentAt, string? Description,
    IReadOnlyList<string> Tags, string? RecurrenceRule, Guid? ShoppingListId, SplitMode SplitMode, IReadOnlyList<ExpenseShareResponse> Shares,
    DateTimeOffset CreatedAt, long Version, Guid? TemplateId);

public sealed record ReportGroup(string Key, string? Label, decimal Total, int Count);

public sealed record ExpenseReportResponse(
    string Currency, DateOnly From, DateOnly To, string GroupBy, decimal Total, decimal PreviousTotal, int Unconverted, IReadOnlyList<ReportGroup> Groups);

public sealed record CategoryRequest(string? Name, Guid? ParentId = null, Guid? LocationId = null, string? Icon = null, string? Color = null);

public sealed record CategoryResponse(Guid Id, Guid? ParentId, Guid? LocationId, Guid? UserId, string? Code, string Name, string? Icon, string? Color, bool IsSystem);

public sealed record TagRequest(string? Name, Guid? LocationId = null);

public sealed record TagResponse(Guid Id, Guid? LocationId, string Name);

public sealed record BudgetRequest(Guid? CategoryId = null, decimal? Amount = null, string? Currency = null, Guid? LocationId = null, int? WarnAtPercent = null);

public sealed record BudgetResponse(
    Guid Id, Guid CategoryId, Guid? LocationId, Guid? UserId, BudgetPeriod Period, decimal Amount, string Currency, int WarnAtPercent,
    decimal Spent, int Percent, BudgetState State);

/// <summary>Стабільні id системних категорій (див. конфігурацію категорій).</summary>
public static class ExpenseCategoryDefaults
{
    public static readonly Guid Groceries = Guid.Parse("0195a000-0000-7000-8000-000000000001");

    public static readonly Guid Other = Guid.Parse("0195a000-0000-7000-8000-00000000000d");
}

/// <summary>
/// Витрати: особисті й локацій, категорії (системні, свої, спільні), теги, звіти у валюті користувача й необов'язкові
/// бюджети. Витрату локації бачать її учасники; особисту — автор, платник і ті, на кого припала частка.
/// </summary>
public static partial class ExpenseEndpoints
{
    public static void MapExpenseEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Expenses");
        group.MapGet("/expenses", List);
        group.MapPost("/expenses", Create);
        group.MapGet("/expenses/report", Report);
        group.MapGet("/expenses/{id:guid}", Get);
        group.MapPatch("/expenses/{id:guid}", Update);
        group.MapDelete("/expenses/{id:guid}", Delete);
        group.MapGet("/expense-categories", Categories);
        group.MapPost("/expense-categories", CreateCategory);
        group.MapGet("/tags", Tags);
        group.MapPost("/tags", CreateTag);
        group.MapGet("/budgets", Budgets);
        group.MapPost("/budgets", CreateBudget);
        group.MapPatch("/budgets/{id:guid}", UpdateBudget);
        group.MapDelete("/budgets/{id:guid}", DeleteBudget);
    }

    internal static Expression<Func<Expense, bool>> VisibleTo(Guid userId, List<Guid> locations) =>
        e => e.UserId == userId || e.PaidBy == userId || e.Shares.Any(s => s.UserId == userId) || (e.LocationId != null && locations.Contains(e.LocationId.Value));

    private static async Task<List<ExpenseResponse>> List(
        DateOnly? from, DateOnly? to, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "category_id")] Guid? categoryId, string? tag,
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "location_id")] Guid? locationId, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var query = await QueryAsync(db, me, from, to, categoryId, tag, locationId, ct);
        var expenses = await query.OrderByDescending(e => e.SpentAt).ThenByDescending(e => e.CreatedAt).Take(500).ToListAsync(ct);
        return await ResponsesAsync(db, expenses, ct);
    }

    internal static async Task<Expense> CreateAsync(
        ExpenseRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct, Guid? templateId = null)
    {
        var expense = new Expense { UserId = me.UserId!.Value, Currency = "UAH", CategoryId = ExpenseCategoryDefaults.Other, TemplateId = templateId };
        await ApplyAsync(db, me, expense, request, create: true, time, ct);
        db.Expenses.Add(expense);
        var debts = AddedDebts(db);
        await db.SaveChangesAsync(ct);
        await DebtsCreatedAsync(db, debts, me.UserId!.Value, time.GetUtcNow(), ct);
        await BudgetsAsync(db, me, time, ct);
        return expense;
    }

    internal static async Task<ExpenseResponse> ResponseAsync(ModeSyncDbContext db, Expense expense, CancellationToken ct) =>
        (await ResponsesAsync(db, [expense], ct))[0];

    private static async Task<IResult> Create(ExpenseRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var expense = await CreateAsync(request, db, me, time, ct);
        return Results.Created($"/expenses/{expense.Id}", await ResponseAsync(db, expense, ct));
    }

    private static async Task<ExpenseResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        await ResponseAsync(db, await LoadAsync(db, me, id, write: false, ct), ct);

    private static async Task<ExpenseResponse> Update(Guid id, ExpenseRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var expense = await LoadAsync(db, me, id, write: true, ct);
        await ApplyAsync(db, me, expense, request, create: false, time, ct);
        var debts = AddedDebts(db);
        await db.SaveChangesAsync(ct);
        await DebtsCreatedAsync(db, debts, me.UserId!.Value, time.GetUtcNow(), ct);
        await BudgetsAsync(db, me, time, ct);
        return await ResponseAsync(db, expense, ct);
    }

    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var expense = await LoadAsync(db, me, id, write: true, ct);
        await DropSharesAsync(db, expense, time, ct);
        db.Expenses.Remove(expense);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Суми в основній валюті користувача за його джерелом і стороною курсу на дату кожної витрати; групування за
    /// категорією (верхнього рівня), тегом, локацією чи платником; поруч — сума за попередній такий самий період.
    /// </summary>
    private static async Task<ExpenseReportResponse> Report(
        DateOnly? from, DateOnly? to, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "group_by")] string? groupBy,
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "location_id")] Guid? locationId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == me.UserId).Select(u => new { u.DefaultCurrency, u.FxSource, u.FxRateSide, u.Timezone }).SingleAsync(ct);
        var today = LocalTime.Today(time.GetUtcNow(), LocalTime.Zone(user.Timezone));
        var start = from ?? new DateOnly(today.Year, today.Month, 1);
        var end = to ?? start.AddMonths(1).AddDays(-1);
        if (end < start)
        {
            throw LocationAccess.Invalid("to", "before_from");
        }

        var by = groupBy ?? "category";
        if (by is not ("category" or "tag" or "location" or "payer"))
        {
            throw LocationAccess.Invalid("group_by", "unknown_value");
        }

        var days = end.DayNumber - start.DayNumber + 1;
        var (prevStart, prevEnd) = (start.AddDays(-days), start.AddDays(-1));
        var expenses = await (await QueryAsync(db, me, prevStart, end, null, null, locationId, ct)).Include(e => e.Tags).ToListAsync(ct);
        var rateOf = await FxLookup.LoadAsync(db, user.FxSource, user.FxRateSide, [.. expenses.Select(e => e.Currency), user.DefaultCurrency], prevStart, end, ct);

        var categories = await db.ExpenseCategories.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var tagIds = expenses.SelectMany(e => e.Tags).Select(x => x.TagId).Distinct().ToList();
        var tagNames = await db.Tags.AsNoTracking().Where(t => tagIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var locationNames = await db.Locations.AsNoTracking().Where(l => me.LocationIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Name, ct);
        Guid Root(Guid id) => categories.TryGetValue(id, out var c) && c.ParentId is { } p ? Root(p) : id;
        IEnumerable<string> Keys(Expense e) => by switch
        {
            "category" => [Root(e.CategoryId).ToString()],
            "tag" => e.Tags.Count == 0 ? ["none"] : e.Tags.Select(t => t.TagId.ToString()),
            "location" => [e.LocationId?.ToString() ?? "personal"],
            _ => [e.Payer.ToString()],
        };
        string? Label(string key) => by switch
        {
            "category" => categories.GetValueOrDefault(Guid.Parse(key))?.Name,
            "tag" => Guid.TryParse(key, out var t) ? tagNames.GetValueOrDefault(t) : null,
            "location" => Guid.TryParse(key, out var l) ? locationNames.GetValueOrDefault(l) : null,
            _ => null,
        };
        ExpenseReport.Line Line(Expense e, string key) => new(key, e.Amount, e.Currency, e.SpentAt);

        var inPeriod = expenses.Where(e => e.SpentAt >= start).ToList();
        var groups = ExpenseReport.Build(inPeriod.SelectMany(e => Keys(e).Select(k => Line(e, k))), user.DefaultCurrency, rateOf);
        var total = ExpenseReport.Build(inPeriod.Select(e => Line(e, "")), user.DefaultCurrency, rateOf);
        var previous = ExpenseReport.Build(expenses.Where(e => e.SpentAt <= prevEnd).Select(e => Line(e, "")), user.DefaultCurrency, rateOf);
        return new(user.DefaultCurrency, start, end, by, total.Total, previous.Total, total.Unconverted,
            [.. groups.Groups.Select(g => new ReportGroup(g.Key, Label(g.Key), g.Total, g.Count))]);
    }

    private static async Task<IQueryable<Expense>> QueryAsync(
        ModeSyncDbContext db, CurrentUser me, DateOnly? from, DateOnly? to, Guid? categoryId, string? tag, Guid? locationId, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var query = db.Expenses.AsNoTracking().Where(VisibleTo(userId, [.. me.LocationIds]));
        query = from is { } f ? query.Where(e => e.SpentAt >= f) : query;
        query = to is { } t ? query.Where(e => e.SpentAt <= t) : query;
        query = locationId is { } l ? query.Where(e => e.LocationId == l) : query;
        if (categoryId is { } c)
        {
            var ids = await SubtreeAsync(db, c, ct);
            query = query.Where(e => ids.Contains(e.CategoryId));
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var name = TagName(tag);
            var tagIds = await db.Tags.Where(x => x.Name == name).Select(x => x.Id).ToListAsync(ct);
            query = query.Where(e => e.Tags.Any(x => tagIds.Contains(x.TagId)));
        }

        return query;
    }

    internal static async Task<List<Guid>> SubtreeAsync(ModeSyncDbContext db, Guid root, CancellationToken ct)
    {
        var all = await db.ExpenseCategories.AsNoTracking().Select(c => new { c.Id, c.ParentId }).ToListAsync(ct);
        var result = new List<Guid> { root };
        for (var i = 0; i < result.Count; i++)
        {
            result.AddRange(all.Where(c => c.ParentId == result[i]).Select(c => c.Id));
        }

        return result;
    }

    private static async Task<Expense> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, bool write, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var expense = await db.Expenses.Include(e => e.Tags).Include(e => e.Shares).Where(VisibleTo(userId, [.. me.LocationIds]))
            .SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "expense_not_found");
        if (write && expense.UserId != userId)
        {
            // Чужу витрату локації змінює Редактор; особисту — лише автор.
            await LocationAccess.RequireAsync(db, me, expense.LocationId ?? throw new AppException(ErrorKind.Forbidden, "expense_author_only"), LocationRole.Editor, ct);
        }

        return expense;
    }

    internal static async Task ApplyAsync(ModeSyncDbContext db, CurrentUser me, Expense e, ExpenseRequest r, bool create, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        if (create || r.Amount is not null)
        {
            e.Amount = r.Amount is > 0 and var a ? decimal.Round(a, 2) == a ? a : throw LocationAccess.Invalid("amount", "max_2_decimals")
                : throw LocationAccess.Invalid("amount", "must_be_positive");
        }

        if (create || r.Currency is not null)
        {
            e.Currency = r.Currency is null
                ? await db.Users.Where(u => u.Id == userId).Select(u => u.DefaultCurrency).SingleAsync(ct)
                : ShoppingEndpoints.Currency(r.Currency);
        }

        if (create && r.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, LocationRole.Member, ct);
            e.LocationId = location;
        }

        if (r.SpentAt is { } spent)
        {
            e.SpentAt = spent;
        }
        else if (create)
        {
            e.SpentAt = LocalTime.Today(time.GetUtcNow(), LocalTime.Zone(await db.Users.Where(u => u.Id == userId).Select(u => u.Timezone).SingleAsync(ct)));
        }

        e.Description = r.Description is null ? e.Description : LocationAccess.Optional(r.Description, Expense.DescriptionMaxLength, "description");
        if (r.RecurrenceRule is not null)
        {
            e.RecurrenceRule = r.RecurrenceRule.Length == 0 ? null
                : Recurrence.Parse(r.RecurrenceRule, out var error) is { } rule ? rule.ToRRule() : throw LocationAccess.Invalid("recurrence_rule", error ?? "unsupported");
        }
        if (r.CategoryId is { } category)
        {
            e.CategoryId = await CategoryVisibleAsync(db, me, category, ct) ? category : throw LocationAccess.Invalid("category_id", "not_found");
        }

        if (r.PaidBy is { } payer && payer != e.Payer)
        {
            var allowed = payer == userId || (e.LocationId is { } l && await db.LocationMembers.AnyAsync(m => m.LocationId == l && m.UserId == payer, ct));
            e.PaidBy = allowed ? payer : throw LocationAccess.Invalid("paid_by", "not_a_member");
        }

        if (r.Tags is not null)
        {
            db.ExpenseTags.RemoveRange(e.Tags);
            e.Tags.Clear();
            foreach (var tag in await TagsAsync(db, userId, e.LocationId, r.Tags, ct))
            {
                e.Tags.Add(new ExpenseTag { ExpenseId = e.Id, TagId = tag.Id });
            }
        }

        await SplitAsync(db, me, e, r, create, time, ct);
    }

    internal static async Task<bool> CategoryVisibleAsync(ModeSyncDbContext db, CurrentUser me, Guid id, CancellationToken ct) =>
        await db.ExpenseCategories.AnyAsync(c => c.Id == id && ((c.UserId == null && c.LocationId == null) || c.UserId == me.UserId
            || (c.LocationId != null && me.LocationIds.Contains(c.LocationId.Value))), ct);

    private static async Task<List<Tag>> TagsAsync(ModeSyncDbContext db, Guid userId, Guid? locationId, IEnumerable<string> names, CancellationToken ct)
    {
        var wanted = names.Select(TagName).Where(n => n.Length > 0).Distinct().ToList();
        var existing = await db.Tags.Where(t => wanted.Contains(t.Name) && (locationId != null ? t.LocationId == locationId : t.UserId == userId && t.LocationId == null)).ToListAsync(ct);
        foreach (var name in wanted.Where(n => existing.All(t => t.Name != n)))
        {
            var tag = new Tag { UserId = userId, LocationId = locationId, Name = name };
            db.Tags.Add(tag);
            existing.Add(tag);
        }

        return existing;
    }

    private static string TagName(string value)
    {
        var name = value.Trim().TrimStart('#').ToLowerInvariant();
        return name.Length <= 60 ? name : throw LocationAccess.Invalid("tags", "max_length:60");
    }

    private static async Task<List<ExpenseResponse>> ResponsesAsync(ModeSyncDbContext db, List<Expense> expenses, CancellationToken ct)
    {
        var ids = expenses.Select(e => e.Id).ToList();
        var tags = await db.ExpenseTags.AsNoTracking().Where(t => ids.Contains(t.ExpenseId))
            .Join(db.Tags, et => et.TagId, t => t.Id, (et, t) => new { et.ExpenseId, t.Name }).ToListAsync(ct);
        var shares = await db.ExpenseShares.AsNoTracking().Where(s => ids.Contains(s.ExpenseId)).ToListAsync(ct);
        return [.. expenses.Select(e => new ExpenseResponse(
            e.Id, e.UserId, e.Payer, e.LocationId, e.CategoryId, e.Amount, e.Currency, e.SpentAt, e.Description,
            [.. tags.Where(t => t.ExpenseId == e.Id).Select(t => t.Name).Order()], e.RecurrenceRule, e.ShoppingListId, e.SplitMode,
            [.. shares.Where(s => s.ExpenseId == e.Id).Select(s => new ExpenseShareResponse(s.UserId, s.Amount, s.DebtId))], e.CreatedAt, e.Version, e.TemplateId))];
    }

    private static async Task<List<CategoryResponse>> Categories(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        [.. (await db.ExpenseCategories.AsNoTracking()
            .Where(c => (c.UserId == null && c.LocationId == null) || c.UserId == me.UserId || (c.LocationId != null && me.LocationIds.Contains(c.LocationId.Value)))
            .OrderBy(c => c.UserId != null || c.LocationId != null).ThenBy(c => c.Name).ToListAsync(ct)).Select(From)];

    private static async Task<IResult> CreateCategory(CategoryRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        if (request.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, LocationRole.Editor, ct);
        }

        if (request.ParentId is { } parent && !await CategoryVisibleAsync(db, me, parent, ct))
        {
            throw LocationAccess.Invalid("parent_id", "not_found");
        }

        var category = new ExpenseCategory
        {
            UserId = request.LocationId is null ? me.UserId : null,
            LocationId = request.LocationId,
            ParentId = request.ParentId,
            Name = LocationAccess.Name(request.Name, 80),
            Icon = request.Icon is null ? null : LocationAccess.Optional(request.Icon, 40, "icon"),
            Color = request.Color is null ? null : LocationAccess.Color(request.Color),
        };
        db.ExpenseCategories.Add(category);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/expense-categories/{category.Id}", From(category));
    }

    private static CategoryResponse From(ExpenseCategory c) =>
        new(c.Id, c.ParentId, c.LocationId, c.UserId, c.Code, c.Name, c.Icon, c.Color, c.UserId is null && c.LocationId is null);

    private static async Task<List<TagResponse>> Tags(ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        await db.Tags.AsNoTracking().Where(t => (t.UserId == me.UserId && t.LocationId == null) || (t.LocationId != null && me.LocationIds.Contains(t.LocationId.Value)))
            .OrderBy(t => t.Name).Select(t => new TagResponse(t.Id, t.LocationId, t.Name)).ToListAsync(ct);

    private static async Task<IResult> CreateTag(TagRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        if (request.LocationId is { } location)
        {
            await LocationAccess.RequireAsync(db, me, location, LocationRole.Member, ct);
        }

        var tag = (await TagsAsync(db, me.UserId!.Value, request.LocationId, [request.Name ?? ""], ct)).SingleOrDefault() ?? throw LocationAccess.Invalid("name", "required");
        await db.SaveChangesAsync(ct);
        return Results.Created($"/tags/{tag.Id}", new TagResponse(tag.Id, tag.LocationId, tag.Name));
    }
}
