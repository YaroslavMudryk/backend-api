using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Recipes;

public sealed class RecipeTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "recipes_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_recipes_with_the_same_ingredient_give_one_item()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var borsch = await RecipeAsync(home, new
        {
            title = "Борщ",
            servings = 4,
            ingredients = new object[] { new { name = "Цибуля", quantity = 1, unit = "шт" }, new { name = "Буряк", quantity = 2, unit = "шт" }, new { name = "Сметана", is_optional = true } },
        });
        var omelette = await RecipeAsync(home, new { title = "Омлет", servings = 2, ingredients = new object[] { new { name = "цибуля ", quantity = 1, unit = "шт" }, new { name = "Яйця", quantity = 3, unit = "шт" } } });
        var list = await (await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "На тиждень" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var listId = list.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await member.PostAsJsonAsync($"/recipes/{borsch}/to-shopping-list", new { list_id = listId, servings = 8 }, Ct)).StatusCode);
        var result = await (await member.PostAsJsonAsync($"/recipes/{omelette}/to-shopping-list", new { list_id = listId }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var items = result.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("name").GetString()!, i => i.GetProperty("quantity").GetDecimal());
        Assert.Equal(3, items.Count);
        Assert.Equal((3m, 4m, 3m), (items["Цибуля"], items["Буряк"], items["Яйця"]));
    }

    [Fact]
    public async Task No_power_filter_works_together_with_search()
    {
        var home = await Household.CreateAsync(api);
        await RecipeAsync(home, new { title = "Салат з капусти", requires_power = false, tags = (string[])["#Швидко"], ingredients = new object[] { new { name = "Капуста" } } });
        await RecipeAsync(home, new { title = "Тушкована капуста", requires_power = true, ingredients = new object[] { new { name = "Капуста" } } });
        await RecipeAsync(home, new { title = "Бутерброд", requires_power = false, ingredients = new object[] { new { name = "Хліб" } } });

        Assert.Equal(["Салат з капусти"], await TitlesAsync(home, "no_power=true&q=капуст"));
        Assert.Equal(["Салат з капусти", "Тушкована капуста"], await TitlesAsync(home, "q=КАПУСТА"));
        Assert.Equal(["Бутерброд", "Салат з капусти"], await TitlesAsync(home, "no_power=true"));
        Assert.Equal(["Салат з капусти"], await TitlesAsync(home, "tag=швидко"));
    }

    public void Dispose() => api.Dispose();

    private static async Task<Guid> RecipeAsync(Household home, object body)
    {
        var response = await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/recipes", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<List<string?>> TitlesAsync(Household home, string query) =>
        [.. (await home.Owner.GetFromJsonAsync<JsonElement>($"/recipes?location_id={home.Location}&{query}", Ct)).EnumerateArray().Select(r => r.GetProperty("title").GetString())];
}
