using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class LocationsTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "locations");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Apartment_template_creates_its_rooms_and_an_everywhere_group_in_one_request()
    {
        var client = await SignInAsync();

        var created = await client.PostAsJsonAsync("/locations", new { name = "Квартира", template = "APARTMENT", color = "#2563EB" }, Ct);
        var location = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("OWNER", location.GetProperty("role").GetString());
        Assert.Equal("#2563eb", location.GetProperty("color").GetString());
        Assert.Equal(
            ["Кухня", "Вітальня", "Спальня", "Ванна", "Балкон", "Коридор"],
            location.GetProperty("zones").EnumerateArray().Select(z => z.GetProperty("name").GetString()));

        var id = location.GetProperty("id").GetGuid();
        var groups = await client.GetFromJsonAsync<JsonElement>($"/locations/{id}/zone-groups", Ct);
        var everywhere = Assert.Single(groups.EnumerateArray());
        Assert.True(everywhere.GetProperty("includes_all").GetBoolean());
        Assert.Equal(6, everywhere.GetProperty("zone_ids").GetArrayLength());

        // Перша локація стає поточною.
        Assert.Equal(id, (await client.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("active_location_id").GetGuid());
    }

    [Fact]
    public async Task Empty_template_has_no_rooms_and_english_users_get_english_names()
    {
        var client = await SignInAsync();
        await client.PatchAsJsonAsync("/me", new { language = "en" }, Ct);

        var empty = await CreateAsync(client, "Garage box", "EMPTY");
        var office = await CreateAsync(client, "Office", "OFFICE");

        Assert.Equal(0, empty.GetProperty("zones").GetArrayLength());
        Assert.Equal("Workspace", office.GetProperty("zones")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Zone_of_another_location_is_not_added_to_a_group()
    {
        var client = await SignInAsync();
        var flat = await CreateAsync(client, "Квартира", "APARTMENT");
        var dacha = await CreateAsync(client, "Дача", "COUNTRY_HOUSE");
        var flatId = flat.GetProperty("id").GetGuid();
        var kitchen = flat.GetProperty("zones")[0].GetProperty("id").GetGuid();
        var bath = flat.GetProperty("zones")[3].GetProperty("id").GetGuid();
        var foreign = dacha.GetProperty("zones")[0].GetProperty("id").GetGuid();

        var bad = await client.PostAsJsonAsync($"/locations/{flatId}/zone-groups", new { name = "Мокрі зони", zone_ids = (Guid[])[kitchen, foreign] }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);

        var ok = await client.PostAsJsonAsync($"/locations/{flatId}/zone-groups", new { name = "Мокрі зони", zone_ids = (Guid[])[kitchen, bath] }, Ct);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var group = await ok.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(new[] { kitchen, bath }.Order(), group.GetProperty("zone_ids").EnumerateArray().Select(z => z.GetGuid()).Order());

        // Видалена кімната зникає з групи.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/locations/{flatId}/zones/{bath}", Ct)).StatusCode);
        var groups = await client.GetFromJsonAsync<JsonElement>($"/locations/{flatId}/zone-groups", Ct);
        var wet = groups.EnumerateArray().Single(g => g.GetProperty("name").GetString() == "Мокрі зони");
        Assert.Equal([kitchen], wet.GetProperty("zone_ids").EnumerateArray().Select(z => z.GetGuid()));
    }

    [Fact]
    public async Task Muted_location_is_marked_and_order_and_pin_are_personal()
    {
        var client = await SignInAsync();
        var flat = (await CreateAsync(client, "Квартира", "APARTMENT")).GetProperty("id").GetGuid();
        var dacha = (await CreateAsync(client, "Дача", "EMPTY")).GetProperty("id").GetGuid();
        var office = (await CreateAsync(client, "Офіс", "OFFICE")).GetProperty("id").GetGuid();

        await client.PatchAsJsonAsync($"/locations/{office}/my-settings", new { home_mode = "MUTED", color = "#c2410c" }, Ct);
        await client.PatchAsJsonAsync($"/locations/{dacha}/my-settings", new { is_pinned = true }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync("/locations/order", new { ids = (Guid[])[office, flat, dacha] }, Ct)).StatusCode);

        var list = (await client.GetFromJsonAsync<JsonElement>("/locations", Ct)).EnumerateArray().ToList();

        Assert.Equal([dacha, office, flat], list.Select(l => l.GetProperty("id").GetGuid()));
        var muted = list.Single(l => l.GetProperty("id").GetGuid() == office);
        Assert.Equal("MUTED", muted.GetProperty("home_mode").GetString());
        Assert.Equal("#c2410c", muted.GetProperty("color").GetString());
        Assert.Equal(JsonValueKind.Null, muted.GetProperty("shared_color").ValueKind);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PutAsJsonAsync("/locations/order", new { ids = (Guid[])[office] }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Members_with_lower_roles_cannot_edit_and_strangers_do_not_see_the_location()
    {
        var owner = await SignInAsync();
        var flat = (await CreateAsync(owner, "Квартира", "APARTMENT")).GetProperty("id").GetGuid();
        var (viewer, viewerEmail) = await SignInWithEmailAsync();
        var stranger = await SignInAsync();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            var viewerId = (await db.Users.SingleAsync(u => u.Email == viewerEmail, Ct)).Id;
            db.LocationMembers.Add(new LocationMember { LocationId = flat, UserId = viewerId, Role = LocationRole.Viewer, JoinedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/locations/{flat}", Ct)).StatusCode);
        var edit = await viewer.PatchAsJsonAsync($"/locations/{flat}", new { name = "Моя" }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
        Assert.Equal("location_role_required", (await edit.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/locations/{flat}/zones", new { name = "Комора" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"/locations/{flat}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await viewer.PatchAsJsonAsync($"/locations/{flat}/my-settings", new { is_pinned = true }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/locations/{flat}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/locations/{flat}/zone-groups", Ct)).StatusCode);
        Assert.Equal(0, (await stranger.GetFromJsonAsync<JsonElement>("/locations", Ct)).GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/locations/{flat}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/locations/{flat}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Context_switch_accepts_only_own_locations_and_their_rooms()
    {
        var client = await SignInAsync();
        var flat = await CreateAsync(client, "Квартира", "APARTMENT");
        var dacha = await CreateAsync(client, "Дача", "COUNTRY_HOUSE");
        var dachaId = dacha.GetProperty("id").GetGuid();
        var kitchen = flat.GetProperty("zones")[0].GetProperty("id").GetGuid();
        var yard = dacha.GetProperty("zones")[3].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/context/switch", new { location_id = dachaId, zone_id = kitchen }, Ct)).StatusCode);
        var me = await (await client.PostAsJsonAsync("/context/switch", new { location_id = dachaId, zone_id = yard }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(dachaId, me.GetProperty("active_location_id").GetGuid());
        Assert.Equal(yard, me.GetProperty("active_zone_id").GetGuid());
        var stranger = await SignInAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsJsonAsync("/context/switch", new { location_id = dachaId }, Ct)).StatusCode);
    }

    private static async Task<JsonElement> CreateAsync(HttpClient client, string name, string template)
    {
        var response = await client.PostAsJsonAsync("/locations", new { name, template }, Ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<HttpClient> SignInAsync() => (await SignInWithEmailAsync()).Client;

    private async Task<(HttpClient Client, string Email)> SignInWithEmailAsync()
    {
        var subject = Guid.NewGuid().ToString("N");
        var email = $"{subject}@example.com";
        var client = api.CreateClient();
        return (client.As(await FakeGoogle.SignInAsync(client, subject, email)), email);
    }

    public void Dispose() => api.Dispose();
}
