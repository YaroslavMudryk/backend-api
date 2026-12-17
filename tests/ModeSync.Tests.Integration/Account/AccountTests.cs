using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Users;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Account;

public sealed class AccountTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "account_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Archive_has_every_module_opens_and_only_the_owner_downloads_it_for_7_days()
    {
        var home = await Household.CreateAsync(api);
        var (bob, bobId) = await home.MemberAsync(LocationRole.Member, "bob");
        var me = home.Owner;
        await TaskAsync(me, home.Location, "Полити розсаду");
        await TaskAsync(bob, home.Location, "Подарунок мамі", "PRIVATE");
        await me.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "На вихідні", currency = "UAH" }, Ct);
        await me.PostAsJsonAsync($"/locations/{home.Location}/recipes", new { title = "Омлет", servings = 2 }, Ct);
        await me.PostAsJsonAsync("/expenses", new { amount = 100, currency = "UAH", location_id = home.Location, split_mode = "EQUAL_ALL", description = "Вечеря" }, Ct);
        await me.PostAsJsonAsync("/events", new { title = "Лікар", starts_at = DateTimeOffset.UtcNow.AddDays(1) }, Ct);
        await me.PutAsJsonAsync($"/me/aliases/{bobId}", new { alias = "Брат" }, Ct);

        var export = await (await me.PostAsJsonAsync("/me/export", new { format = "JSON" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = export.GetProperty("id").GetGuid();
        await TriggerExportsAsync();
        Assert.Equal("READY", (await WaitReadyAsync(me, id)).GetProperty("status").GetString());

        var download = await me.GetAsync($"/me/exports/{id}/download", Ct);
        Assert.Equal("application/zip", download.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(await download.Content.ReadAsStreamAsync(Ct));
        var files = zip.Entries.Select(e => e.Name).ToHashSet();
        foreach (var module in (string[])["profile", "notification_settings", "aliases", "locations", "tasks", "shopping_lists", "shopping_items", "recipes", "expenses", "debts", "events", "reminders"])
        {
            Assert.Contains(module + ".json", files);
        }

        Assert.Equal(["Полити розсаду"], Read(zip, "tasks.json").EnumerateArray().Select(t => t.GetProperty("title").GetString()));
        Assert.Equal("Брат", Read(zip, "aliases.json")[0].GetProperty("alias").GetString());
        Assert.Equal("Вечеря", Read(zip, "expenses.json")[0].GetProperty("description").GetString());
        Assert.Equal("Омлет", Read(zip, "recipes.json")[0].GetProperty("title").GetString());
        Assert.Equal("Лікар", Read(zip, "events.json")[0].GetProperty("title").GetString());

        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/me/exports/{id}/download", Ct)).StatusCode);
        await home.DbAsync(db => db.DataExports.Where(e => e.Id == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        Assert.Equal(HttpStatusCode.Gone, (await me.GetAsync($"/me/exports/{id}/download", Ct)).StatusCode);
    }

    [Fact]
    public async Task Csv_export_and_at_most_three_exports_a_day()
    {
        var (me, _) = await Household.UserAsync(api, "csv");
        var id = (await (await me.PostAsJsonAsync("/me/export", new { format = "CSV_ZIP" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await me.PostAsJsonAsync("/me/export", new { }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, (await me.PostAsJsonAsync("/me/export", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await me.PostAsJsonAsync("/me/export", new { }, Ct)).StatusCode);

        await TriggerExportsAsync();
        await WaitReadyAsync(me, id);
        using var zip = new ZipArchive(await (await me.GetAsync($"/me/exports/{id}/download", Ct)).Content.ReadAsStreamAsync(Ct));
        using var reader = new StreamReader(zip.GetEntry("profile.csv")!.Open());
        Assert.StartsWith("email,display_name,", await reader.ReadLineAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_the_account_passes_locations_to_the_highest_role_earliest_joined_and_keeps_shared_data()
    {
        var home = await Household.CreateAsync(api);
        var (_, lateId) = await home.MemberAsync(LocationRole.Editor, "late");
        var (early, earlyId) = await home.MemberAsync(LocationRole.Editor, "early");
        await home.MemberAsync(LocationRole.Member, "member");
        await home.DbAsync(db => db.LocationMembers.Where(m => m.UserId == earlyId).ExecuteUpdateAsync(s => s.SetProperty(m => m.JoinedAt, DateTimeOffset.UtcNow.AddDays(-30)), Ct));
        var me = home.Owner;
        var solo = (await (await me.PostAsJsonAsync("/locations", new { name = "Дача", template = "EMPTY" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await TaskAsync(me, home.Location, "Винести сміття");
        await TaskAsync(me, home.Location, "Мій секрет", "PRIVATE");
        (await me.PostAsJsonAsync("/expenses", new { amount = 80, currency = "UAH", description = "Кава наодинці" }, Ct)).EnsureSuccessStatusCode();
        (await me.PostAsJsonAsync("/expenses", new
        {
            amount = 100, currency = "UAH", location_id = home.Location, split_mode = "EQUAL_SELECTED", user_ids = (Guid[])[home.OwnerId, earlyId], description = "Спільна вечеря",
        }, Ct)).EnsureSuccessStatusCode();
        var neighbour = (await (await me.PostAsJsonAsync("/contacts", new { name = "Сусід Петро" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        (await me.PostAsJsonAsync("/debts", new { contact_id = neighbour, direction = "OWES_ME", amount = 500, currency = "UAH" }, Ct)).EnsureSuccessStatusCode();

        var preview = await me.GetFromJsonAsync<JsonElement>("/me/deletion-preview", Ct);
        Assert.Equal(earlyId, preview.GetProperty("transferred")[0].GetProperty("new_owner_id").GetGuid());
        Assert.Equal(solo, preview.GetProperty("deleted")[0].GetProperty("id").GetGuid());

        using var wrong = new HttpRequestMessage(HttpMethod.Delete, "/me") { Content = JsonContent.Create(new { confirm_email = "nope@example.com" }) };
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.SendAsync(wrong, Ct)).StatusCode);
        var email = await home.DbAsync(db => db.Users.Where(u => u.Id == home.OwnerId).Select(u => u.Email).SingleAsync(Ct));
        using var delete = new HttpRequestMessage(HttpMethod.Delete, "/me") { Content = JsonContent.Create(new { confirm_email = email }) };
        Assert.Equal(HttpStatusCode.NoContent, (await me.SendAsync(delete, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await me.GetAsync("/me", Ct)).StatusCode);
        var roles = await home.DbAsync(db => db.LocationMembers.Where(m => m.LocationId == home.Location).ToDictionaryAsync(m => m.UserId, m => m.Role, Ct));
        Assert.Equal(LocationRole.Owner, roles[earlyId]);
        Assert.Equal(LocationRole.Editor, roles[lateId]);
        Assert.False(roles.ContainsKey(home.OwnerId));
        Assert.Single(roles, r => r.Value == LocationRole.Owner);
        Assert.False(await home.DbAsync(db => db.Locations.AnyAsync(l => l.Id == solo, Ct)));

        var titles = (await early.GetFromJsonAsync<JsonElement>($"/tasks?location_id={home.Location}", Ct)).EnumerateArray().Select(t => t.GetProperty("title").GetString()).ToList();
        Assert.Contains("Винести сміття", titles);
        Assert.False(await home.DbAsync(db => db.Tasks.IgnoreQueryFilters().AnyAsync(t => t.Title == "Мій секрет", Ct)));
        var user = await home.DbAsync(db => db.Users.SingleAsync(u => u.Id == home.OwnerId, Ct));
        Assert.Equal((UserStatus.Deleted, null), (user.Status, user.DisplayName));
        Assert.DoesNotContain("@example.com", user.Email, StringComparison.Ordinal);
        Assert.False(await home.DbAsync(db => db.UserIdentities.AnyAsync(i => i.UserId == home.OwnerId, Ct)));
        Assert.False(await home.DbAsync(db => db.Expenses.IgnoreQueryFilters().AnyAsync(e => e.Description == "Кава наодинці", Ct)));
        Assert.True(await home.DbAsync(db => db.Expenses.IgnoreQueryFilters().AnyAsync(e => e.Description == "Спільна вечеря", Ct)));
        Assert.False(await home.DbAsync(db => db.Contacts.IgnoreQueryFilters().AnyAsync(c => c.Id == neighbour, Ct)));
        Assert.Single((await early.GetFromJsonAsync<JsonElement>("/debts", Ct)).EnumerateArray());
        Assert.Contains((await early.GetFromJsonAsync<JsonElement>("/notifications", Ct)).EnumerateArray(), n => n.GetProperty("type_key").GetString() == "sharing.ownership_received");
    }

    private static async Task TaskAsync(HttpClient client, Guid location, string title, string visibility = "SHARED") =>
        (await client.PostAsJsonAsync("/tasks", new { location_id = location, title, visibility, zone_scope = "CUSTOM_PLACE", place_text = "Кухня" }, Ct)).EnsureSuccessStatusCode();

    private async Task TriggerExportsAsync()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        (await admin.PostAsync("/admin/jobs/DataExportJob/trigger", null, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> WaitReadyAsync(HttpClient me, Guid id)
    {
        for (var i = 0; i < 100; i++)
        {
            var export = (await me.GetFromJsonAsync<JsonElement>("/me/exports", Ct)).EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == id);
            if (export.GetProperty("status").GetString() is "READY" or "FAILED")
            {
                return export;
            }

            await Task.Delay(200, Ct);
        }

        throw new TimeoutException();
    }

    private static JsonElement Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

    public void Dispose() => api.Dispose();
}
