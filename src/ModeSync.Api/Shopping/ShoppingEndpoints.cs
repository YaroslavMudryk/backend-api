using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Domain;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Shopping;

public sealed record ShoppingListRequest(
    string? Title = null,
    string? Icon = null,
    string? Color = null,
    DuePreset? DuePreset = null,
    DateTimeOffset? DueAt = null,
    AssigneeMode? AssigneeMode = null,
    IReadOnlyList<Guid>? AssigneeUserIds = null,
    decimal? Budget = null,
    string? Currency = null,
    ShoppingGrouping? Grouping = null,
    Guid? DefaultCategoryId = null,
    SplitMode? DefaultSplitMode = null,
    IReadOnlyList<Guid>? DefaultSplitUserIds = null,
    ShoppingListVisibility? Visibility = null,
    ShoppingListStatus? Status = null);

public sealed record ShoppingItemRequest(
    string? Name = null,
    decimal? Quantity = null,
    string? Unit = null,
    string? StoreSection = null,
    decimal? EstimatedPrice = null,
    decimal? ActualPrice = null,
    ShoppingPriority? Priority = null,
    string? Note = null,
    string? Url = null,
    SplitMode? SplitMode = null,
    IReadOnlyList<Guid>? SplitUserIds = null,
    bool? IsRecurring = null,
    bool? IsBought = null,
    IReadOnlyList<ShoppingItemRequest>? Items = null);

public sealed record ShoppingItemResponse(
    Guid Id, Guid ListId, string Name, decimal? Quantity, string? Unit, string? StoreSection, decimal? EstimatedPrice, decimal? ActualPrice,
    ShoppingPriority Priority, string? Note, string? Url, SplitMode? SplitMode, IReadOnlyList<Guid>? SplitUserIds, bool IsRecurring, Guid? SourceRecipeId,
    bool IsBought, Guid? BoughtBy, DateTimeOffset? BoughtAt, Guid AddedBy, Guid? ExpenseId, int SortOrder, long Version)
{
    public static ShoppingItemResponse From(ShoppingItem i) => new(
        i.Id, i.ListId, i.Name, i.Quantity, i.Unit, i.StoreSection, i.EstimatedPrice, i.ActualPrice, i.Priority, i.Note, i.Url, i.SplitMode, i.SplitUserIds,
        i.IsRecurring, i.SourceRecipeId, i.IsBought, i.BoughtBy, i.BoughtAt, i.AddedBy, i.ExpenseId, i.SortOrder, i.Version);
}

/// <summary>Орієнтовна сума (за невідміченими), куплено / залишилось, фактично витрачено, залишок бюджету.</summary>
/// <summary>Куди перенести: наявний список (<c>list_id</c>) або новий у тій самій локації (<c>new_list_title</c>).</summary>
public sealed record MoveItemRequest(ShoppingMoveMode Mode = ShoppingMoveMode.Move, Guid? ListId = null, string? NewListTitle = null);

public sealed record ShoppingSummary(int Total, int Bought, int Left, decimal Estimated, decimal Spent, decimal? BudgetLeft);

public sealed record ShoppingListResponse(
    Guid Id, Guid LocationId, Guid CreatedBy, string Title, string? Icon, string? Color, DuePreset DuePreset, DateTimeOffset? DueAt, bool IsOverdue,
    AssigneeMode AssigneeMode, IReadOnlyList<Guid> AssigneeUserIds, decimal? Budget, string? Currency, ShoppingGrouping Grouping, Guid? DefaultCategoryId,
    SplitMode DefaultSplitMode, IReadOnlyList<Guid> DefaultSplitUserIds, ShoppingListVisibility Visibility, ShoppingListStatus Status, Guid? ExpenseId,
    ShoppingSummary Summary, IReadOnlyList<ShoppingItemResponse>? Items, long Version)
{
    public static ShoppingListResponse From(ShoppingList l, DateTimeOffset now, bool withItems) => new(
        l.Id, l.LocationId, l.CreatedBy, l.Title, l.Icon, l.Color, l.DuePreset, l.DueAt, l.DueAt < now && l.Status == ShoppingListStatus.Active,
        l.AssigneeMode, l.AssigneeUserIds, l.Budget, l.Currency, l.Grouping, l.DefaultCategoryId, l.DefaultSplitMode, l.DefaultSplitUserIds,
        l.Visibility, l.Status, l.ExpenseId, Summarize(l), withItems ? [.. Ordered(l).Select(ShoppingItemResponse.From)] : null, l.Version);

    private static ShoppingSummary Summarize(ShoppingList l)
    {
        var bought = l.Items.Count(i => i.IsBought);
        var estimated = l.Items.Where(i => !i.IsBought).Sum(i => (i.EstimatedPrice ?? 0) * (i.Quantity is > 0 and var q && i.Unit is null ? q : 1));
        var spent = l.Items.Where(i => i.IsBought).Sum(i => i.ActualPrice ?? 0);
        return new(l.Items.Count, bought, l.Items.Count - bought, estimated, spent, l.Budget - spent);
    }

    /// <summary>Невідмічені вгорі; далі за групуванням списку, потім за порядком додавання.</summary>
    private static IEnumerable<ShoppingItem> Ordered(ShoppingList l) =>
        l.Items.OrderBy(i => i.IsBought)
            .ThenBy(i => l.Grouping == ShoppingGrouping.StoreSection ? i.StoreSection ?? "\uffff" : "")
            .ThenBy(i => l.Grouping == ShoppingGrouping.Priority ? (int)i.Priority : 0)
            .ThenBy(i => i.SortOrder);
}

/// <summary>
/// Списки покупок локації. Списки створює й налаштовує Редактор (свій приватний — Учасник); позиції додає й відмічає
/// Учасник, змінює чужі — Редактор. Приватний список бачить лише автор. Відмітки різних людей не губляться:
/// при конфлікті версій зміна застосовується повторно до свіжого запису.
/// </summary>
public static partial class ShoppingEndpoints
{
    public static Expression<Func<ShoppingList, bool>> VisibleTo(Guid? userId) =>
        l => l.Visibility == ShoppingListVisibility.Shared || l.CreatedBy == userId;

    public static void MapShoppingEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Shopping");
        group.MapGet("/locations/{id:guid}/shopping-lists", List);
        group.MapPost("/locations/{id:guid}/shopping-lists", Create);
        group.MapGet("/shopping-lists/{id:guid}", Get);
        group.MapGet("/shopping-lists/{id:guid}/summary", async (Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
            (await Get(id, db, me, time, ct)).Summary);
        group.MapPatch("/shopping-lists/{id:guid}", Update);
        group.MapDelete("/shopping-lists/{id:guid}", Delete);
        group.MapPost("/shopping-lists/{id:guid}/items", AddItems);
        group.MapPatch("/shopping-items/{id:guid}", UpdateItem);
        group.MapDelete("/shopping-items/{id:guid}", DeleteItem);
        group.MapPost("/shopping-items/{id:guid}/purchase", Purchase);
        group.MapPost("/shopping-items/{id:guid}/move", Move);
        group.MapPost("/shopping-lists/{id:guid}/complete", Complete);
    }

    private static async Task<List<ShoppingListResponse>> List(
        Guid id, string? status, string? due, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "assigned_to")] string? assignedTo,
        ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var member = await LocationAccess.RequireAsync(db, me, id, LocationRole.Viewer, ct);
        var state = LocationAccess.Code<ShoppingListStatus>(status, "status") ?? ShoppingListStatus.Active;
        var lists = await db.ShoppingLists.AsNoTracking().Include(l => l.Items).Where(VisibleTo(me.UserId))
            .Where(l => l.LocationId == id && l.Status == state).OrderBy(l => l.DueAt ?? DateTimeOffset.MaxValue).ThenBy(l => l.CreatedAt).ToListAsync(ct);
        var now = time.GetUtcNow();
        var zone = LocalTime.Zone(member.Location.TimeZone);
        var today = LocalTime.Today(now, zone);
        if (LocationAccess.Code<DueFilter>(due, "due") is { } filter)
        {
            lists = [.. lists.Where(l => filter switch
            {
                DueFilter.None => l.DueAt is null,
                DueFilter.Overdue => l.DueAt < now,
                DueFilter.Today => l.DueAt is { } at && LocalTime.DateOf(at, zone) == today,
                DueFilter.Tomorrow => l.DueAt is { } at && LocalTime.DateOf(at, zone) == today.AddDays(1),
                _ => l.DuePreset == DuePreset.Weekend || l.DueAt is { } at && LocalTime.DateOf(at, zone).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
            })];
        }

        if (assignedTo == "me")
        {
            lists = [.. lists.Where(l => l.AssigneeMode == AssigneeMode.AllMembers || l.AssigneeUserIds.Contains(me.UserId!.Value))];
        }

        return [.. lists.Select(l => ShoppingListResponse.From(l, now, withItems: false))];
    }

    private static async Task<IResult> Create(Guid id, ShoppingListRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var isPrivate = request.Visibility == ShoppingListVisibility.Private;
        var member = await LocationAccess.RequireAsync(db, me, id, isPrivate ? LocationRole.Member : LocationRole.Editor, ct);
        var list = new ShoppingList { LocationId = id, CreatedBy = me.UserId!.Value, Title = "" };
        await ApplyAsync(list, request, member, db, time, create: true, ct);
        db.ShoppingLists.Add(list);
        await db.SaveChangesAsync(ct);
        await AssignedAsync(db, list, [], me.UserId.Value, time.GetUtcNow(), ct);
        return Results.Created($"/shopping-lists/{list.Id}", ShoppingListResponse.From(list, time.GetUtcNow(), withItems: true));
    }

    private static async Task<ShoppingListResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct) =>
        ShoppingListResponse.From((await LoadAsync(db, me, id, LocationRole.Viewer, ct)).List, time.GetUtcNow(), withItems: true);

    private static async Task<ShoppingListResponse> Update(Guid id, ShoppingListRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (list, member) = await LoadAsync(db, me, id, LocationRole.Viewer, ct);
        RequireListEditor(list, member, me);
        var before = await ResponsibleAsync(db, list, ct);
        await ApplyAsync(list, request, member, db, time, create: false, ct);
        await db.SaveChangesAsync(ct);
        await AssignedAsync(db, list, before, me.UserId!.Value, time.GetUtcNow(), ct);
        return ShoppingListResponse.From(list, time.GetUtcNow(), withItems: true);
    }

    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var (list, member) = await LoadAsync(db, me, id, LocationRole.Viewer, ct);
        RequireListEditor(list, member, me);
        db.ShoppingItems.RemoveRange(list.Items);
        db.ShoppingLists.Remove(list);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Одна позиція або кілька (<c>items</c>); обов'язкова лише назва.</summary>
    private static async Task<IResult> AddItems(Guid id, ShoppingItemRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var (list, _) = await LoadAsync(db, me, id, LocationRole.Member, ct);
        var added = Add(db, list, request.Items ?? [request], me.UserId!.Value, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return Results.Created($"/shopping-lists/{id}", added.Select(ShoppingItemResponse.From).ToList());
    }

    internal static List<ShoppingItem> Add(ModeSyncDbContext db, ShoppingList list, IEnumerable<ShoppingItemRequest> requests, Guid userId, DateTimeOffset now, Guid? id = null)
    {
        var order = list.Items.Count == 0 ? 0 : list.Items.Max(i => i.SortOrder) + 1;
        var added = new List<ShoppingItem>();
        foreach (var r in requests)
        {
            var item = new ShoppingItem { Id = id ?? Guid.CreateVersion7(), ListId = list.Id, LocationId = list.LocationId, AddedBy = userId, Name = "", SortOrder = order++ };
            ApplyItem(item, r, create: true, userId, now);
            db.ShoppingItems.Add(item);
            if (!list.Items.Contains(item))
            {
                // Список не відстежується — EF не додасть позицію в колекцію сам.
                list.Items.Add(item);
            }
            added.Add(item);
        }

        return added;
    }

    /// <summary>
    /// Зміна позиції. Відмітку «куплено» й фактичну ціну ставить Учасник; решту полів — автор позиції або Редактор.
    /// Якщо запис змінив хтось інший між читанням і збереженням, зміна застосовується ще раз до свіжої версії.
    /// </summary>
    internal static async Task<ShoppingItemResponse> UpdateItem(Guid id, ShoppingItemRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var item = await db.ShoppingItems.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "shopping_item_not_found");
            var (_, member) = await LoadAsync(db, me, item.ListId, LocationRole.Member, ct);
            var editsDetails = request with { IsBought = null, ActualPrice = null } != new ShoppingItemRequest();
            if (editsDetails && item.AddedBy != me.UserId && member.Role < LocationRole.Editor)
            {
                throw new AppException(ErrorKind.Forbidden, "location_role_required");
            }

            var wasBought = item.IsBought;
            ApplyItem(item, request, create: false, me.UserId!.Value, time.GetUtcNow());
            try
            {
                await db.SaveChangesAsync(ct);
                if (wasBought != item.IsBought && item.LinkedItemId is { } linkedId
                    && await db.ShoppingItems.SingleOrDefaultAsync(i => i.Id == linkedId, ct) is { } linked && linked.IsBought != item.IsBought)
                {
                    (linked.IsBought, linked.BoughtBy, linked.BoughtAt) = (item.IsBought, item.BoughtBy, item.BoughtAt);
                    await db.SaveChangesAsync(ct);
                }

                if (!wasBought && item.IsBought)
                {
                    await BoughtAsync(db, item, me.UserId.Value, time.GetUtcNow(), ct);
                }

                return ShoppingItemResponse.From(item);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>Перенести позицію в інший список або скопіювати її туди (копія й оригінал пов'язані відміткою «куплено»).</summary>
    private static async Task<ShoppingItemResponse> Move(Guid id, MoveItemRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var item = await db.ShoppingItems.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "shopping_item_not_found");
        var (source, member) = await LoadAsync(db, me, item.ListId, LocationRole.Member, ct);
        if (request.Mode == ShoppingMoveMode.Move && item.AddedBy != me.UserId && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        ShoppingList target;
        if (request.ListId is { } listId)
        {
            target = listId == source.Id ? throw LocationAccess.Invalid("list_id", "same_list") : (await LoadAsync(db, me, listId, LocationRole.Member, ct)).List;
        }
        else if (!string.IsNullOrWhiteSpace(request.NewListTitle))
        {
            if (source.Visibility != ShoppingListVisibility.Private && member.Role < LocationRole.Editor)
            {
                throw new AppException(ErrorKind.Forbidden, "location_role_required");
            }

            target = new ShoppingList
            {
                LocationId = source.LocationId, CreatedBy = me.UserId!.Value, Title = request.NewListTitle.Trim()[..Math.Min(request.NewListTitle.Trim().Length, ShoppingList.TitleMaxLength)],
                Currency = source.Currency, Visibility = source.Visibility,
            };
            db.ShoppingLists.Add(target);
        }
        else
        {
            throw LocationAccess.Invalid("list_id", "required");
        }

        var order = target.Items.Count == 0 ? 0 : target.Items.Max(i => i.SortOrder) + 1;
        if (request.Mode == ShoppingMoveMode.Move)
        {
            (item.ListId, item.LocationId, item.SortOrder) = (target.Id, target.LocationId, order);
            await db.SaveChangesAsync(ct);
            return ShoppingItemResponse.From(item);
        }

        var copy = new ShoppingItem
        {
            ListId = target.Id, LocationId = target.LocationId, AddedBy = me.UserId!.Value, Name = item.Name, Quantity = item.Quantity, Unit = item.Unit,
            StoreSection = item.StoreSection, EstimatedPrice = item.EstimatedPrice, Priority = item.Priority, Note = item.Note, Url = item.Url,
            IsRecurring = item.IsRecurring, SourceRecipeId = item.SourceRecipeId, IsBought = item.IsBought, BoughtBy = item.BoughtBy, BoughtAt = item.BoughtAt,
            SortOrder = order, LinkedItemId = item.Id,
        };
        db.ShoppingItems.Add(copy);
        item.LinkedItemId = copy.Id;
        await db.SaveChangesAsync(ct);
        return ShoppingItemResponse.From(copy);
    }

    internal static async Task<IResult> DeleteItem(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var item = await db.ShoppingItems.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "shopping_item_not_found");
        var (_, member) = await LoadAsync(db, me, item.ListId, LocationRole.Member, ct);
        if (item.AddedBy != me.UserId && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }

        db.ShoppingItems.Remove(item);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    internal static async Task<(ShoppingList List, LocationMember Member)> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, LocationRole atLeast, CancellationToken ct)
    {
        var list = await db.ShoppingLists.Include(l => l.Items).Where(VisibleTo(me.UserId)).SingleOrDefaultAsync(l => l.Id == id, ct)
            ?? throw new AppException(ErrorKind.NotFound, "shopping_list_not_found");
        var member = await LocationAccess.RequireAsync(db, me, list.LocationId, LocationRole.Viewer, ct);
        var needed = list.Visibility == ShoppingListVisibility.Private ? LocationRole.Member : atLeast;
        return member.Role >= needed ? (list, member) : throw new AppException(ErrorKind.Forbidden, "location_role_required");
    }

    private static void RequireListEditor(ShoppingList list, LocationMember member, CurrentUser me)
    {
        var own = list.Visibility == ShoppingListVisibility.Private && list.CreatedBy == me.UserId;
        if (!own && member.Role < LocationRole.Editor)
        {
            throw new AppException(ErrorKind.Forbidden, "location_role_required");
        }
    }

    private static async Task ApplyAsync(ShoppingList list, ShoppingListRequest r, LocationMember member, ModeSyncDbContext db, TimeProvider time, bool create, CancellationToken ct)
    {
        if (create || r.Title is not null)
        {
            list.Title = LocationAccess.Name(r.Title, ShoppingList.TitleMaxLength, "title");
        }

        list.Icon = r.Icon is null ? list.Icon : LocationAccess.Optional(r.Icon, 40, "icon");
        list.Color = r.Color is null ? list.Color : LocationAccess.Color(r.Color);
        list.Grouping = r.Grouping ?? list.Grouping;
        list.Status = r.Status ?? list.Status;
        list.DefaultCategoryId = r.DefaultCategoryId ?? list.DefaultCategoryId;
        if (r.Visibility is { } visibility && visibility != list.Visibility)
        {
            if (!create && list.CreatedBy != member.UserId)
            {
                throw new AppException(ErrorKind.Forbidden, "location_role_required");
            }

            list.Visibility = visibility;
        }

        if (r.Budget is { } budget)
        {
            list.Budget = budget > 0 ? budget : budget == 0 ? null : throw LocationAccess.Invalid("budget", "must_be_positive");
        }

        if (r.Currency is not null || (create && list.Budget is not null))
        {
            list.Currency = Currency(r.Currency ?? "UAH");
        }

        var members = await db.LocationMembers.Where(m => m.LocationId == list.LocationId).Select(m => m.UserId).ToListAsync(ct);
        if (r.AssigneeMode is not null || r.AssigneeUserIds is not null)
        {
            list.AssigneeMode = r.AssigneeMode ?? (r.AssigneeUserIds is { Count: > 0 } ? AssigneeMode.Users : list.AssigneeMode);
            list.AssigneeUserIds = list.AssigneeMode == AssigneeMode.Users ? Members(r.AssigneeUserIds ?? list.AssigneeUserIds, members, "assignee_user_ids") : [];
        }

        if (r.DefaultSplitMode is not null || r.DefaultSplitUserIds is not null)
        {
            list.DefaultSplitMode = r.DefaultSplitMode ?? list.DefaultSplitMode;
            list.DefaultSplitUserIds = list.DefaultSplitMode == SplitMode.EqualSelected
                ? Members(r.DefaultSplitUserIds ?? list.DefaultSplitUserIds, members, "default_split_user_ids") : [];
        }

        if (r.DuePreset is not null || r.DueAt is not null)
        {
            var now = time.GetUtcNow();
            var zone = LocalTime.Zone(member.Location.TimeZone);
            var today = LocalTime.Today(now, zone);
            var preset = r.DuePreset ?? DuePreset.Custom;
            DateOnly? date = preset switch
            {
                DuePreset.None => null,
                DuePreset.Today => today,
                DuePreset.Tomorrow => today.AddDays(1),
                DuePreset.Weekend => today.AddDays(((int)DayOfWeek.Sunday - (int)today.DayOfWeek + 7) % 7),
                _ => null,
            };
            list.DuePreset = preset;
            list.DueAt = preset == DuePreset.Custom ? r.DueAt ?? throw LocationAccess.Invalid("due_at", "required")
                : date is { } d ? LocalTime.ToUtc(d, new TimeOnly(23, 59, 59), zone) : null;
        }
    }

    private static void ApplyItem(ShoppingItem item, ShoppingItemRequest r, bool create, Guid userId, DateTimeOffset now)
    {
        if (create || r.Name is not null)
        {
            item.Name = LocationAccess.Name(r.Name, ShoppingItem.NameMaxLength, "name");
        }

        item.Quantity = r.Quantity is { } q ? q > 0 ? q : throw LocationAccess.Invalid("quantity", "must_be_positive") : item.Quantity;
        item.Unit = r.Unit is null ? item.Unit : LocationAccess.Optional(r.Unit, 20, "unit");
        item.StoreSection = r.StoreSection is null ? item.StoreSection : LocationAccess.Optional(r.StoreSection, 60, "store_section");
        item.EstimatedPrice = r.EstimatedPrice is { } e ? e >= 0 ? e : throw LocationAccess.Invalid("estimated_price", "must_be_positive") : item.EstimatedPrice;
        item.ActualPrice = r.ActualPrice is { } a ? a >= 0 ? a : throw LocationAccess.Invalid("actual_price", "must_be_positive") : item.ActualPrice;
        item.Priority = r.Priority ?? item.Priority;
        item.Note = r.Note is null ? item.Note : LocationAccess.Optional(r.Note, 1000, "note");
        item.Url = r.Url is null ? item.Url : LocationAccess.Optional(r.Url, 1000, "url");
        item.SplitMode = r.SplitMode ?? item.SplitMode;
        item.SplitUserIds = r.SplitUserIds is null ? item.SplitUserIds : [.. r.SplitUserIds];
        item.IsRecurring = r.IsRecurring ?? item.IsRecurring;
        if (r.IsBought is { } bought && bought != item.IsBought)
        {
            (item.IsBought, item.BoughtBy, item.BoughtAt) = bought ? (true, userId, now) : (false, (Guid?)null, (DateTimeOffset?)null);
        }
    }

    private static List<Guid> Members(IEnumerable<Guid> ids, List<Guid> members, string field)
    {
        var list = ids.Distinct().ToList();
        return list.All(members.Contains) ? list : throw LocationAccess.Invalid(field, "not_a_member");
    }

    internal static string Currency(string value) =>
        value.Trim().ToUpperInvariant() is { Length: 3 } code && code.All(char.IsAsciiLetterUpper) ? code : throw LocationAccess.Invalid("currency", "iso_4217");
}
