using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Shopping;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Recipes;
using ModeSync.Domain.Shopping;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Recipes;

public sealed record IngredientRequest(string? Name, decimal? Quantity = null, string? Unit = null, string? StoreSection = null, bool? IsOptional = null);

public sealed record RecipeRequest(
    string? Title = null,
    string? Description = null,
    IReadOnlyList<string>? Steps = null,
    int? Servings = null,
    int? PrepMinutes = null,
    int? CookMinutes = null,
    bool? RequiresPower = null,
    IReadOnlyList<string>? Equipment = null,
    IReadOnlyList<string>? Tags = null,
    string? PhotoUrl = null,
    Guid? ZoneId = null,
    IReadOnlyList<IngredientRequest>? Ingredients = null);

public sealed record IngredientResponse(Guid Id, string Name, decimal? Quantity, string? Unit, string? StoreSection, bool IsOptional);

public sealed record RecipeResponse(
    Guid Id, Guid LocationId, Guid? ZoneId, Guid CreatedBy, string Title, string? Description, IReadOnlyList<string> Steps, int Servings,
    int? PrepMinutes, int? CookMinutes, bool RequiresPower, IReadOnlyList<string> Equipment, IReadOnlyList<string> Tags, string? PhotoUrl,
    IReadOnlyList<IngredientResponse> Ingredients, long Version)
{
    public static RecipeResponse From(Recipe r) => new(
        r.Id, r.LocationId, r.ZoneId, r.CreatedBy, r.Title, r.Description, r.Steps, r.Servings, r.PrepMinutes, r.CookMinutes, r.RequiresPower,
        r.Equipment, r.Tags, r.PhotoUrl,
        [.. r.Ingredients.OrderBy(i => i.SortOrder).Select(i => new IngredientResponse(i.Id, i.Name, i.Quantity, i.Unit, i.StoreSection, i.IsOptional))], r.Version);
}

public sealed record ToShoppingListRequest(Guid? ListId, int? Servings = null, bool? IncludeOptional = null);

/// <summary>
/// Рецепти локації: читають усі учасники, створюють і змінюють від Редактора. Інгредієнти переносяться в список
/// покупок однією дією з урахуванням порцій; однакова позиція (назва й одиниця) об'єднується з наявною некупленою.
/// </summary>
public static class RecipeEndpoints
{
    public static void MapRecipeEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("").WithTags("Recipes");
        group.MapGet("/recipes", List);
        group.MapPost("/locations/{id:guid}/recipes", Create);
        group.MapGet("/recipes/{id:guid}", Get);
        group.MapPatch("/recipes/{id:guid}", Update);
        group.MapDelete("/recipes/{id:guid}", Delete);
        group.MapPost("/recipes/{id:guid}/to-shopping-list", ToShoppingList);
    }

    /// <summary>Пошук за назвою, описом й інгредієнтами; фільтри за локацією, тегом і «без електрики» діють разом.</summary>
    private static async Task<List<RecipeResponse>> List(
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "location_id")] Guid? locationId, string? tag, [Microsoft.AspNetCore.Mvc.FromQuery(Name = "no_power")] bool? noPower,
        string? q, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var query = db.Recipes.AsNoTracking().Include(r => r.Ingredients).AsQueryable();
        if (locationId is { } lid)
        {
            await LocationAccess.RequireAsync(db, me, lid, LocationRole.Viewer, ct);
            query = query.Where(r => r.LocationId == lid);
        }

        if (noPower == true)
        {
            query = query.Where(r => !r.RequiresPower);
        }

        if (!string.IsNullOrWhiteSpace(tag))
        {
            var t = tag.Trim().ToLowerInvariant();
            query = query.Where(r => r.Tags.Contains(t));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = $"%{q.Trim().Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)}%";
            query = query.Where(r => EF.Functions.ILike(r.Title, pattern) || (r.Description != null && EF.Functions.ILike(r.Description, pattern))
                || r.Ingredients.Any(i => EF.Functions.ILike(i.Name, pattern)));
        }

        return [.. (await query.OrderBy(r => r.Title).ToListAsync(ct)).Select(RecipeResponse.From)];
    }

    private static async Task<IResult> Create(Guid id, RecipeRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        await LocationAccess.RequireAsync(db, me, id, LocationRole.Editor, ct);
        var recipe = new Recipe { LocationId = id, CreatedBy = me.UserId!.Value, Title = "" };
        await ApplyAsync(db, recipe, request, create: true, ct);
        db.Recipes.Add(recipe);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/recipes/{recipe.Id}", RecipeResponse.From(recipe));
    }

    private static async Task<RecipeResponse> Get(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct) =>
        RecipeResponse.From(await LoadAsync(db, me, id, LocationRole.Viewer, ct));

    private static async Task<RecipeResponse> Update(Guid id, RecipeRequest request, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var recipe = await LoadAsync(db, me, id, LocationRole.Editor, ct);
        await ApplyAsync(db, recipe, request, create: false, ct);
        await db.SaveChangesAsync(ct);
        return RecipeResponse.From(recipe);
    }

    private static async Task<IResult> Delete(Guid id, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        db.Recipes.Remove(await LoadAsync(db, me, id, LocationRole.Editor, ct));
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    /// <summary>Додати інгредієнти в список (Учасник і вище); кількість масштабується на <c>servings</c>.</summary>
    private static async Task<ShoppingListResponse> ToShoppingList(Guid id, ToShoppingListRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var recipe = await LoadAsync(db, me, id, LocationRole.Viewer, ct);
        var (list, _) = await ShoppingEndpoints.LoadAsync(db, me, request.ListId ?? throw LocationAccess.Invalid("list_id", "required"), LocationRole.Member, ct);
        var servings = request.Servings ?? recipe.Servings;
        if (servings < 1)
        {
            throw LocationAccess.Invalid("servings", "must_be_positive");
        }

        var factor = (decimal)servings / recipe.Servings;
        var now = time.GetUtcNow();
        foreach (var ingredient in recipe.Ingredients.Where(i => request.IncludeOptional == true || !i.IsOptional).OrderBy(i => i.SortOrder))
        {
            var quantity = ingredient.Quantity * factor is { } q ? Math.Round(q, 3) : (decimal?)null;
            var same = list.Items.FirstOrDefault(i => !i.IsBought && Same(i.Name, ingredient.Name) && Same(i.Unit, ingredient.Unit));
            if (same is null)
            {
                var added = ShoppingEndpoints.Add(db, list, [new ShoppingItemRequest(ingredient.Name, quantity, ingredient.Unit, ingredient.StoreSection)], me.UserId!.Value, now);
                added[0].SourceRecipeId = recipe.Id;
            }
            else if (same.Quantity is { } existing && quantity is { } more)
            {
                same.Quantity = existing + more;
            }
        }

        await db.SaveChangesAsync(ct);
        return ShoppingListResponse.From(list, now, withItems: true);
    }

    private static bool Same(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static async Task<Recipe> LoadAsync(ModeSyncDbContext db, CurrentUser me, Guid id, LocationRole atLeast, CancellationToken ct)
    {
        var recipe = await db.Recipes.Include(r => r.Ingredients).SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new AppException(ErrorKind.NotFound, "recipe_not_found");
        await LocationAccess.RequireAsync(db, me, recipe.LocationId, atLeast, ct);
        return recipe;
    }

    internal static async Task ApplyAsync(ModeSyncDbContext db, Recipe recipe, RecipeRequest r, bool create, CancellationToken ct)
    {
        if (create || r.Title is not null)
        {
            recipe.Title = LocationAccess.Name(r.Title, Recipe.TitleMaxLength, "title");
        }

        recipe.Description = r.Description is null ? recipe.Description : LocationAccess.Optional(r.Description, 4000, "description");
        recipe.PhotoUrl = r.PhotoUrl is null ? recipe.PhotoUrl : LocationAccess.Optional(r.PhotoUrl, 1000, "photo_url");
        recipe.Servings = r.Servings is { } s ? s is >= 1 and <= 100 ? s : throw LocationAccess.Invalid("servings", "range_1_100") : recipe.Servings;
        recipe.PrepMinutes = r.PrepMinutes is { } p ? p >= 0 ? p : throw LocationAccess.Invalid("prep_minutes", "must_be_positive") : recipe.PrepMinutes;
        recipe.CookMinutes = r.CookMinutes is { } c ? c >= 0 ? c : throw LocationAccess.Invalid("cook_minutes", "must_be_positive") : recipe.CookMinutes;
        recipe.RequiresPower = r.RequiresPower ?? recipe.RequiresPower;
        recipe.Steps = r.Steps is null ? recipe.Steps : [.. r.Steps.Select(x => x.Trim()).Where(x => x.Length > 0)];
        recipe.Equipment = r.Equipment is null ? recipe.Equipment : [.. r.Equipment.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct()];
        recipe.Tags = r.Tags is null ? recipe.Tags : [.. r.Tags.Select(x => x.Trim().TrimStart('#').ToLowerInvariant()).Where(x => x.Length > 0).Distinct()];
        if (r.ZoneId is { } zone)
        {
            recipe.ZoneId = await db.Zones.AnyAsync(z => z.Id == zone && z.LocationId == recipe.LocationId, ct) ? zone : throw LocationAccess.Invalid("zone_id", "not_in_location");
        }

        if (r.Ingredients is { } ingredients)
        {
            db.RemoveRange(recipe.Ingredients);
            recipe.Ingredients.Clear();
            foreach (var (i, index) in ingredients.Select((x, n) => (x, n)))
            {
                var ingredient = new RecipeIngredient
                {
                    RecipeId = recipe.Id,
                    Name = LocationAccess.Name(i.Name, 200, "ingredients"),
                    Quantity = i.Quantity is { } q ? q > 0 ? q : throw LocationAccess.Invalid("ingredients", "quantity_must_be_positive") : null,
                    Unit = i.Unit is null ? null : LocationAccess.Optional(i.Unit, 20, "ingredients"),
                    StoreSection = i.StoreSection is null ? null : LocationAccess.Optional(i.StoreSection, 60, "ingredients"),
                    IsOptional = i.IsOptional ?? false,
                    SortOrder = index,
                };
                db.Add(ingredient);
                recipe.Ingredients.Add(ingredient);
            }
        }
    }
}
