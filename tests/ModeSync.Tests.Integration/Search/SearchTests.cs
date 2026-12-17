using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Search;

public sealed class SearchTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "search_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Search_finds_records_from_every_module_but_not_someone_elses_private_ones()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Editor);
        var (stranger, _) = await Household.UserAsync(api, "stranger");
        async Task Post(HttpClient client, string path, object body) =>
            Assert.True((await client.PostAsJsonAsync(path, body, Ct)).IsSuccessStatusCode, path);

        await Post(home.Owner, "/tasks", new { location_id = home.Location, title = "Купити фарбу для паркану" });
        await Post(home.Owner, "/tasks", new { location_id = home.Location, title = "Фарба: подарунок-сюрприз", visibility = "PRIVATE", zone_scope = "CUSTOM_PLACE", place_text = "Шафа" });
        await Post(home.Owner, "/events", new { location_id = home.Location, title = "Фарбування паркану", starts_at = DateTimeOffset.UtcNow.AddDays(2) });
        var list = (await (await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "Будівельний" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await Post(home.Owner, $"/shopping-lists/{list}/items", new { name = "Фарба біла 2 л" });
        await Post(home.Owner, $"/locations/{home.Location}/recipes", new { title = "Фарбовані яйця", servings = 4 });

        var hits = await member.GetFromJsonAsync<JsonElement>("/search?q=фарб", Ct);
        var found = hits.EnumerateArray().Select(h => (h.GetProperty("kind").GetString(), h.GetProperty("title").GetString())).ToList();

        Assert.Contains(("TASK", "Купити фарбу для паркану"), found);
        Assert.Contains(("EVENT", "Фарбування паркану"), found);
        Assert.Contains(("SHOPPING_ITEM", "Фарба біла 2 л"), found);
        Assert.Contains(("RECIPE", "Фарбовані яйця"), found);
        Assert.DoesNotContain(found, h => h.Item2 == "Фарба: подарунок-сюрприз");
        var own = await home.Owner.GetFromJsonAsync<JsonElement>("/search?q=сюрприз", Ct);
        Assert.True(own.EnumerateArray().Any(h => h.GetProperty("kind").GetString() == "TASK"), own.ToString() + (await home.Owner.GetStringAsync("/search?q=фарб", Ct)));
        Assert.Equal(0, (await stranger.GetFromJsonAsync<JsonElement>("/search?q=фарб", Ct)).GetArrayLength());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await member.GetAsync("/search?q=ф", Ct)).StatusCode);
    }

    public void Dispose() => api.Dispose();
}
