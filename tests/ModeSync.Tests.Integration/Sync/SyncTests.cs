using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Sync;

public sealed class SyncTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "sync_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Same_batch_sent_twice_changes_nothing_the_second_time()
    {
        var (me, _, location) = await HouseholdAsync();
        var task = Guid.CreateVersion7();
        var batch = new
        {
            device_id = Guid.NewGuid(),
            ops = new object[]
            {
                new { op_id = Guid.NewGuid(), entity_type = "task", entity_id = task, action = "CREATE", fields = new { location_id = location, title = "Купити батарейки" } },
                new { op_id = Guid.NewGuid(), entity_type = "task", entity_id = task, action = "UPDATE", base_version = 1, fields = new { description = "AA, 4 шт" } },
            },
        };

        var first = await (await me.PostAsJsonAsync("/sync/ops", batch, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var second = await (await me.PostAsJsonAsync("/sync/ops", batch, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.All(first.GetProperty("results").EnumerateArray(), r => Assert.Equal("APPLIED", r.GetProperty("status").GetString()));
        Assert.Equal(first.GetProperty("results").ToString(), second.GetProperty("results").ToString());
        var stored = await DbAsync(db => db.Tasks.IgnoreQueryFilters().Where(t => t.Id == task).Select(t => new { t.Version, t.Description }).SingleAsync(Ct));
        Assert.Equal((2L, "AA, 4 шт"), (stored.Version, stored.Description));
        Assert.Equal(2, await DbAsync(db => db.EntityChanges.CountAsync(c => c.EntityId == task, Ct)));
    }

    [Fact]
    public async Task Different_fields_merge_and_the_same_text_field_becomes_a_conflict()
    {
        var (me, other, location) = await HouseholdAsync();
        var created = await me.PostAsJsonAsync("/tasks", new { location_id = location, title = "Котел", description = "Перевірити тиск" }, Ct);
        var task = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        // Оля онлайн змінила опис; я офлайн від версії 1 змінив назву й опис, і ще термін.
        await other.PatchAsJsonAsync($"/tasks/{task}", new { description = "Тиск 1.5 бар" }, Ct);
        var result = await (await me.PostAsJsonAsync("/sync/ops", new
        {
            ops = new object[]
            {
                new { op_id = Guid.NewGuid(), entity_type = "task", entity_id = task, action = "UPDATE", base_version = 1, fields = new { title = "Котел у підвалі", description = "Долити воду" } },
            },
        }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var op = result.GetProperty("results")[0];
        Assert.Equal("CONFLICT", op.GetProperty("status").GetString());
        var stored = await DbAsync(db => db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).Where(t => t.Id == task).Select(t => new { t.Title, t.Description }).SingleAsync(Ct));
        Assert.Equal(("Котел у підвалі", "Тиск 1.5 бар"), (stored.Title, stored.Description));

        var conflicts = await me.GetFromJsonAsync<JsonElement>("/sync/conflicts", Ct);
        var conflict = conflicts[0];
        Assert.Equal(("FIELD_CONFLICT", "description"), (conflict.GetProperty("kind").GetString(), conflict.GetProperty("fields")[0].GetString()));
        Assert.Equal("Перевірити тиск", conflict.GetProperty("base_values").GetProperty("description").GetString());
        Assert.Equal("Тиск 1.5 бар", conflict.GetProperty("server_values").GetProperty("description").GetString());

        var resolved = await me.PostAsJsonAsync($"/sync/conflicts/{conflict.GetProperty("id").GetGuid()}/resolve", new { resolution = "KEEP_MINE" }, Ct);
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Equal("Долити воду", await DbAsync(db => db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).Where(t => t.Id == task).Select(t => t.Description).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Editing_a_deleted_task_and_deleting_an_edited_one_become_conflicts()
    {
        var (me, other, location) = await HouseholdAsync();
        var a = await CreateAsync(me, location, "Перша");
        var b = await CreateAsync(me, location, "Друга");
        await other.DeleteAsync($"/tasks/{a}", Ct);
        await other.PatchAsJsonAsync($"/tasks/{b}", new { title = "Друга, змінена" }, Ct);

        var result = await (await me.PostAsJsonAsync("/sync/ops", new
        {
            ops = new object[]
            {
                new { op_id = Guid.NewGuid(), entity_type = "task", entity_id = a, action = "UPDATE", base_version = 1, fields = new { title = "Перша!" } },
                new { op_id = Guid.NewGuid(), entity_type = "task", entity_id = b, action = "DELETE", base_version = 1 },
            },
        }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.All(result.GetProperty("results").EnumerateArray(), r => Assert.Equal("CONFLICT", r.GetProperty("status").GetString()));
        var kinds = (await me.GetFromJsonAsync<JsonElement>("/sync/conflicts", Ct)).EnumerateArray().Select(c => c.GetProperty("kind").GetString()).Order();
        Assert.Equal(["DELETE_EDITED", "EDIT_DELETED"], kinds);
        Assert.True(await DbAsync(db => db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.LocationFilter]).AnyAsync(t => t.Id == b, Ct)));
    }

    [Fact]
    public async Task Changes_since_a_cursor_bring_everything_visible_and_nothing_private()
    {
        var (me, other, location) = await HouseholdAsync();
        var start = (await other.GetFromJsonAsync<JsonElement>("/sync/changes?since=0", Ct)).GetProperty("cursor").GetInt64();
        await me.PostAsJsonAsync("/tasks", new { location_id = location, title = "Секрет", visibility = "PRIVATE" }, Ct);
        var shared = await CreateAsync(me, location, "Для всіх");
        await me.PatchAsJsonAsync($"/tasks/{shared}", new { title = "Для всіх!" }, Ct);

        var page = await other.GetFromJsonAsync<JsonElement>($"/sync/changes?since={start}&limit=1", Ct);
        Assert.True(page.GetProperty("has_more").GetBoolean());
        var rest = await other.GetFromJsonAsync<JsonElement>($"/sync/changes?since={page.GetProperty("cursor").GetInt64()}", Ct);

        var all = page.GetProperty("changes").EnumerateArray().Concat(rest.GetProperty("changes").EnumerateArray()).ToList();
        Assert.Equal(["task.created", "task.updated"], all.Select(c => c.GetProperty("type").GetString()));
        Assert.All(all, c => Assert.Equal(shared, c.GetProperty("entity_id").GetGuid()));
        Assert.Equal("Для всіх", all[0].GetProperty("changes").GetProperty("title").GetProperty("new").GetString());
        Assert.False(rest.GetProperty("resync_required").GetBoolean());
    }

    [Fact]
    public async Task Ops_of_a_removed_member_are_rejected()
    {
        var (me, other, location) = await HouseholdAsync();
        var task = await CreateAsync(me, location, "Справа");
        await DbAsync(db => db.LocationMembers.Where(m => m.LocationId == location && m.Role == LocationRole.Editor).ExecuteDeleteAsync(Ct));

        var result = await (await other.PostAsJsonAsync("/sync/ops", new
        {
            ops = new object[] { new { op_id = Guid.NewGuid(), entity_type = "task", entity_id = task, action = "UPDATE", base_version = 1, fields = new { title = "Моє" } } },
        }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal("REJECTED", result.GetProperty("results")[0].GetProperty("status").GetString());
    }

    public void Dispose() => api.Dispose();

    private async Task<(HttpClient Me, HttpClient Other, Guid Location)> HouseholdAsync()
    {
        var me = await UserAsync("me");
        var other = await UserAsync("ola");
        var created = await me.PostAsJsonAsync("/locations", new { name = "Квартира", template = "EMPTY" }, Ct);
        var location = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await DbAsync(async db =>
        {
            var ola = await db.Users.Where(u => u.Email.StartsWith("ola")).Select(u => u.Id).SingleAsync(Ct);
            db.LocationMembers.Add(new LocationMember { LocationId = location, UserId = ola, Role = LocationRole.Editor, JoinedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync(Ct);
        });
        return (me, other, location);
    }

    private async Task<HttpClient> UserAsync(string prefix)
    {
        var subject = prefix + Guid.NewGuid().ToString("N")[..8];
        return api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com"));
    }

    private static async Task<Guid> CreateAsync(HttpClient client, Guid location, string title)
    {
        var response = await client.PostAsJsonAsync("/tasks", new { location_id = location, title }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }
}
