using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Shopping;

public sealed class ShoppingTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "shop_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["RateLimits:Policies:global:Rules:0:Limit"] = "1000", ["RateLimits:Policies:global:Rules:0:Burst"] = "1000" },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Item_with_only_a_name_is_created_in_a_plain_list()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var list = await ListAsync(home, new { title = "Закупка на тиждень" });

        var added = await member.PostAsJsonAsync($"/shopping-lists/{list}/items", new { name = "Хліб" }, Ct);
        var batch = await member.PostAsJsonAsync($"/shopping-lists/{list}/items", new { items = new object[] { new { name = "Молоко", quantity = 2, unit = "л" }, new { name = "Сир" } } }, Ct);

        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var item = (await added.Content.ReadFromJsonAsync<JsonElement>(Ct))[0];
        Assert.Equal(("Хліб", JsonValueKind.Null, "NORMAL"), (item.GetProperty("name").GetString(), item.GetProperty("quantity").ValueKind, item.GetProperty("priority").GetString()));
        Assert.Equal(2, (await batch.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetArrayLength());
        var full = await member.GetFromJsonAsync<JsonElement>($"/shopping-lists/{list}", Ct);
        Assert.Equal(("NONE", "SHARED", 3), (full.GetProperty("due_preset").GetString(), full.GetProperty("visibility").GetString(), full.GetProperty("summary").GetProperty("left").GetInt32()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await member.PostAsJsonAsync($"/shopping-lists/{list}/items", new { quantity = 1 }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Two_members_marking_items_at_once_lose_nothing()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var list = await ListAsync(home, new { title = "Сільпо" });
        var items = (await (await home.Owner.PostAsJsonAsync($"/shopping-lists/{list}/items",
                new { items = Enumerable.Range(1, 10).Select(i => new { name = $"Позиція {i}" }).ToArray() }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

        // Обидва відмічають усе одночасно, а один ще й ставить фактичну ціну.
        var marks = items.SelectMany(id => new[]
        {
            home.Owner.PatchAsJsonAsync($"/shopping-items/{id}", new { is_bought = true }, Ct),
            member.PatchAsJsonAsync($"/shopping-items/{id}", new { actual_price = 10 }, Ct),
        });
        var responses = await Task.WhenAll(marks);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var summary = await member.GetFromJsonAsync<JsonElement>($"/shopping-lists/{list}/summary", Ct);
        Assert.Equal((10, 0, 100m), (summary.GetProperty("bought").GetInt32(), summary.GetProperty("left").GetInt32(), summary.GetProperty("spent").GetDecimal()));
    }

    [Fact]
    public async Task Private_list_is_visible_only_to_its_author()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var mine = await ListAsync(home, new { title = "Подарунки", visibility = "PRIVATE" }, member);
        await ListAsync(home, new { title = "Продукти" });

        Assert.Equal(HttpStatusCode.NotFound, (await home.Owner.GetAsync($"/shopping-lists/{mine}", Ct)).StatusCode);
        Assert.Equal(["Продукти"], (await home.Owner.GetFromJsonAsync<JsonElement>($"/locations/{home.Location}/shopping-lists", Ct))
            .EnumerateArray().Select(l => l.GetProperty("title").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "Спільний" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Offline_item_ops_apply_and_bought_wins_over_a_later_edit()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var list = await ListAsync(home, new { title = "Дача" });
        var id = Guid.CreateVersion7();
        var created = await SyncAsync(member, new { op_id = Guid.NewGuid(), entity_type = "shopping_item", entity_id = id, action = "CREATE", fields = new { list_id = list, name = "Вугілля" } });
        Assert.Equal("APPLIED", created.GetProperty("status").GetString());

        await home.Owner.PatchAsJsonAsync($"/shopping-items/{id}", new { is_bought = true }, Ct);
        var offline = await SyncAsync(member, new { op_id = Guid.NewGuid(), entity_type = "shopping_item", entity_id = id, action = "UPDATE", base_version = created.GetProperty("version").GetInt64(), fields = new { is_bought = false, quantity = 3 } });

        Assert.Equal("APPLIED", offline.GetProperty("status").GetString());
        var item = (await member.GetFromJsonAsync<JsonElement>($"/shopping-lists/{list}", Ct)).GetProperty("items")[0];
        Assert.Equal((true, 3m), (item.GetProperty("is_bought").GetBoolean(), item.GetProperty("quantity").GetDecimal()));
    }

    public void Dispose() => api.Dispose();

    [Fact]
    public async Task Moved_item_leaves_the_first_list_and_a_copy_shares_the_bought_mark()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var week = await ListAsync(home, new { title = "Тиждень" });
        var market = await ListAsync(home, new { title = "Ринок" });
        var items = await (await member.PostAsJsonAsync($"/shopping-lists/{week}/items", new { items = new object[] { new { name = "Картопля" }, new { name = "Яйця" } } }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var (potato, eggs) = (items[0].GetProperty("id").GetGuid(), items[1].GetProperty("id").GetGuid());

        var moved = await member.PostAsJsonAsync($"/shopping-items/{potato}/move", new { mode = "MOVE", list_id = market }, Ct);
        var copied = await (await member.PostAsJsonAsync($"/shopping-items/{eggs}/move", new { mode = "COPY", list_id = market }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(["Яйця"], await NamesAsync(member, week));
        Assert.Equal(["Картопля", "Яйця"], await NamesAsync(member, market));

        // «Куплено» на копії ставить «куплено» й оригіналу.
        await member.PatchAsJsonAsync($"/shopping-items/{copied.GetProperty("id").GetGuid()}", new { is_bought = true }, Ct);
        var original = (await member.GetFromJsonAsync<JsonElement>($"/shopping-lists/{week}", Ct)).GetProperty("items")[0];
        Assert.True(original.GetProperty("is_bought").GetBoolean());

        // Новий список у тій самій локації може створити лише Редактор.
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"/shopping-items/{eggs}/move", new { mode = "COPY", new_list_title = "Аптека" }, Ct)).StatusCode);
        var fresh = await (await home.Owner.PostAsJsonAsync($"/shopping-items/{eggs}/move", new { mode = "MOVE", new_list_title = "Аптека" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(["Яйця"], await NamesAsync(member, fresh.GetProperty("list_id").GetGuid()));
        Assert.Empty(await NamesAsync(member, week));
    }

    private static async Task<List<string?>> NamesAsync(HttpClient client, Guid list) =>
        [.. (await client.GetFromJsonAsync<JsonElement>($"/shopping-lists/{list}", Ct)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()).Order()];

    private static async Task<Guid> ListAsync(Household home, object body, HttpClient? client = null)
    {
        var response = await (client ?? home.Owner).PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> SyncAsync(HttpClient client, object op)
    {
        var response = await client.PostAsJsonAsync("/sync/ops", new { ops = new[] { op } }, Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("results")[0];
    }
}
