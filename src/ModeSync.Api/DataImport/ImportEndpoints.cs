using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Locations;
using ModeSync.Api.Money;
using ModeSync.Api.Recipes;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Money;
using ModeSync.Domain.Recipes;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.DataImport;

/// <param name="Csv">Текст CSV з рядком заголовків; роздільник — кома або крапка з комою.</param>
/// <param name="Commit"><c>false</c> (типово) — лише попередній перегляд, нічого не створюється.</param>
/// <param name="LocationId">Локація для рецептів (потрібна роль Редактор).</param>
public sealed record ImportRequest(string? Csv, bool? Commit = null, Guid? LocationId = null);

/// <param name="Row">Номер рядка даних (без заголовка), з 1.</param>
/// <param name="Errors">Поле → код помилки; порожньо — рядок буде створено.</param>
public sealed record ImportRow(int Row, IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string> Errors);

public sealed record ImportResponse(IReadOnlyList<string> Columns, IReadOnlyList<ImportRow> Rows, int Valid, int Created);

/// <summary>
/// Масовий імпорт CSV (макет Import): контакти, витрати, рецепти. Перший запит — попередній перегляд із помилками
/// кожного рядка; створення лише з <c>commit: true</c>, і тоді — тільки рядків без помилок, однією транзакцією.
/// Кожен рядок перевіряється тим самим кодом, що й створення через API, але без збереження.
/// </summary>
public static class ImportEndpoints
{
    public const int MaxRows = 1000;

    public const int MaxLength = 1_000_000;

    private static readonly Dictionary<string, string[]> Columns = new()
    {
        ["contacts"] = ["name", "phone", "email", "note"],
        ["expenses"] = ["date", "amount", "currency", "category", "description"],
        ["recipes"] = ["title", "servings", "ingredients", "steps", "description"],
    };

    public static void MapImportEndpoints(this RouteGroupBuilder api) =>
        api.MapPost("/imports/{kind}", Import).WithTags("Imports");

    private static async Task<ImportResponse> Import(string kind, ImportRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var columns = Columns.GetValueOrDefault(kind) ?? throw new AppException(ErrorKind.NotFound, "import_kind_not_found");
        var csv = request.Csv is { Length: > 0 and <= MaxLength } text ? text : throw LocationAccess.Invalid("csv", "required_max_1mb");
        if (kind == "recipes")
        {
            await LocationAccess.RequireAsync(db, me, request.LocationId ?? throw LocationAccess.Invalid("location_id", "required"), LocationRole.Editor, ct);
        }

        var table = Parse(csv);
        var header = table.Count > 0 ? table[0].Select(h => h.Trim().ToLowerInvariant()).ToList() : [];
        if (!header.Contains(columns[0]))
        {
            throw LocationAccess.Invalid("csv", $"header_needs_{columns[0]}");
        }

        if (table.Count - 1 > MaxRows)
        {
            throw LocationAccess.Invalid("csv", "max_1000_rows");
        }

        var categories = kind == "expenses" ? await CategoriesAsync(db, me, ct) : [];
        var rows = new List<ImportRow>();
        var valid = new List<object>();
        foreach (var (cells, n) in table.Skip(1).Select((c, i) => (c, i + 1)))
        {
            var values = columns.ToDictionary(c => c, c => header.IndexOf(c) is var i and >= 0 && i < cells.Count ? cells[i].Trim() : "");
            var errors = new Dictionary<string, string>();
            object? entity = null;
            try
            {
                entity = kind switch
                {
                    "contacts" => await DebtEndpoints.ContactAsync(new ContactRequest(values["name"], Blank(values["phone"]), Blank(values["email"]), Blank(values["note"])), db, me, ct),
                    "expenses" => await ExpenseAsync(values, categories, errors, db, me, time, ct),
                    _ => await RecipeAsync(values, request.LocationId!.Value, errors, db, me, ct),
                };
            }
            catch (AppException ex)
            {
                foreach (var (field, codes) in ex.Errors ?? new Dictionary<string, string[]> { ["row"] = [ex.ErrorCode] })
                {
                    errors.TryAdd(field, codes[0]);
                }
            }

            rows.Add(new ImportRow(n, values, errors));
            if (errors.Count == 0 && entity is not null)
            {
                valid.Add(entity);
            }
        }

        // Перевірка нічого не зберігала; для створення додаємо лише справні рядки й зберігаємо одним викликом.
        db.ChangeTracker.Clear();
        if (request.Commit == true && valid.Count > 0)
        {
            foreach (var entity in valid)
            {
                db.Add(entity);
                if (entity is Recipe recipe)
                {
                    db.AddRange(recipe.Ingredients);
                }
            }

            await db.SaveChangesAsync(ct);
        }

        return new ImportResponse(columns, rows, valid.Count, request.Commit == true ? valid.Count : 0);
    }

    private static string? Blank(string value) => value.Length == 0 ? null : value;

    private static async Task<Dictionary<string, Guid>> CategoriesAsync(ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var visible = await db.ExpenseCategories.AsNoTracking()
            .Where(c => (c.UserId == null && c.LocationId == null) || c.UserId == me.UserId || (c.LocationId != null && me.LocationIds.Contains(c.LocationId.Value)))
            .Select(c => new { c.Id, c.Name, c.Code }).ToListAsync(ct);
        var byName = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in visible)
        {
            byName.TryAdd(c.Name, c.Id);
            if (c.Code is not null)
            {
                byName.TryAdd(c.Code, c.Id);
            }
        }

        return byName;
    }

    private static async Task<Expense?> ExpenseAsync(
        Dictionary<string, string> v, Dictionary<string, Guid> categories, Dictionary<string, string> errors, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        DateOnly? date = v["date"].Length == 0 ? null
            : DateOnly.TryParseExact(v["date"], ["yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : Error(errors, "date", "yyyy_mm_dd_or_dd_mm_yyyy");
        var amount = decimal.TryParse(v["amount"].Replace(',', '.').Replace(" ", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) ? a
            : Error<decimal>(errors, "amount", "not_a_number");
        Guid? category = v["category"].Length == 0 ? ExpenseCategoryDefaults.Other
            : categories.TryGetValue(v["category"], out var c) ? c : Error<Guid>(errors, "category", "not_found");
        if (errors.Count > 0)
        {
            return null;
        }

        var expense = new Expense { UserId = me.UserId!.Value, Currency = "UAH", CategoryId = ExpenseCategoryDefaults.Other };
        await ExpenseEndpoints.ApplyAsync(db, me, expense, new ExpenseRequest(amount, Blank(v["currency"]), date, Blank(v["description"]), category), create: true, time, ct);
        return expense;
    }

    /// <summary><c>ingredients</c>: «Борошно 500 г; Яйця 3»; <c>steps</c>: кроки через «|».</summary>
    private static async Task<Recipe?> RecipeAsync(
        Dictionary<string, string> v, Guid location, Dictionary<string, string> errors, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        int? servings = v["servings"].Length == 0 ? null : int.TryParse(v["servings"], out var s) ? s : Error<int>(errors, "servings", "not_a_number");
        if (errors.Count > 0)
        {
            return null;
        }

        var ingredients = v["ingredients"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Ingredient).ToList();
        var steps = v["steps"].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var recipe = new Recipe { LocationId = location, CreatedBy = me.UserId!.Value, Title = "" };
        await RecipeEndpoints.ApplyAsync(db, recipe, new RecipeRequest(v["title"], Blank(v["description"]), steps, servings, Ingredients: ingredients), create: true, ct);
        return recipe;
    }

    /// <summary>«Борошно 500 г» → назва, кількість, одиниця; без числа — лише назва.</summary>
    private static IngredientRequest Ingredient(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = words.Length - 1; i > 0; i--)
        {
            if (decimal.TryParse(words[i].Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var quantity))
            {
                return new IngredientRequest(string.Join(' ', words[..i]), quantity, i + 1 < words.Length ? string.Join(' ', words[(i + 1)..]) : null);
            }
        }

        return new IngredientRequest(text);
    }

    private static T? Error<T>(Dictionary<string, string> errors, string field, string code)
        where T : struct
    {
        errors[field] = code;
        return null;
    }

    private static DateOnly? Error(Dictionary<string, string> errors, string field, string code) => Error<DateOnly>(errors, field, code);

    /// <summary>CSV за RFC 4180: лапки, подвоєні лапки, переноси в лапках; роздільник — кома чи крапка з комою (що частіше в першому рядку).</summary>
    public static List<List<string>> Parse(string text)
    {
        var firstLine = text.Split('\n')[0];
        var delimiter = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == delimiter)
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else if (c != '\r' && c != '﻿')
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return [.. rows.Where(r => r.Any(f => f.Trim().Length > 0))];
    }
}
