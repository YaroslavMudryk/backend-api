using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;
using Quartz;

namespace ModeSync.Tests.Integration.Api;

public sealed class TasksTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "tasks");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Snoozed_task_leaves_today_until_the_new_due_date()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var viewer = await MemberAsync(location.Id, LocationRole.Viewer);
        var task = await CreateAsync(owner, new { location_id = location.Id, title = "Помити вікна", due_preset = "TODAY" });
        var id = Id(task);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PatchAsJsonAsync($"/tasks/{id}/snooze", new { until = DateTimeOffset.UtcNow.AddHours(-1) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PatchAsJsonAsync($"/tasks/{id}/snooze", new { until = DateTimeOffset.UtcNow.AddDays(2) }, Ct)).StatusCode);
        var later = DateTimeOffset.UtcNow.AddDays(2);
        var snoozed = await (await owner.PatchAsJsonAsync($"/tasks/{id}/snooze", new { until = later }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(later.ToUnixTimeSeconds(), snoozed.GetProperty("due_at").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.Equal("TODO", snoozed.GetProperty("status").GetString());
        Assert.DoesNotContain("Помити вікна", Titles(await owner.GetFromJsonAsync<JsonElement>($"/tasks/today?location_id={location.Id}", Ct)));
        Assert.Contains((await owner.GetFromJsonAsync<JsonElement>($"/tasks/{id}/activity", Ct)).EnumerateArray(), a => a.GetProperty("action").GetString() == "SNOOZED");
    }

    [Fact]
    public async Task Private_task_is_invisible_to_other_members()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var olya = await MemberAsync(location.Id, LocationRole.Editor);

        var secret = await CreateAsync(owner, new { location_id = location.Id, title = "Сюрприз", visibility = "PRIVATE", zone_scope = "CUSTOM_PLACE", place_text = "Шафа" });
        await CreateAsync(owner, new { location_id = location.Id, title = "Винести сміття" });

        Assert.Equal(["Винести сміття"], Titles(await olya.GetFromJsonAsync<JsonElement>($"/tasks?location_id={location.Id}", Ct)));
        Assert.Equal(["Винести сміття"], Titles(await olya.GetFromJsonAsync<JsonElement>($"/tasks/today?location_id={location.Id}", Ct)));
        Assert.Equal(HttpStatusCode.NotFound, (await olya.GetAsync($"/tasks/{Id(secret)}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await olya.PatchAsync($"/tasks/{Id(secret)}/complete", null, Ct)).StatusCode);
        Assert.Equal(0, (await olya.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}/places", Ct)).GetArrayLength());
        Assert.Equal(2, (await owner.GetFromJsonAsync<JsonElement>($"/tasks?location_id={location.Id}", Ct)).GetArrayLength());
    }

    [Fact]
    public async Task Custom_place_requires_text_up_to_60_chars_and_shows_in_every_room()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var tooLong = await owner.PostAsJsonAsync("/tasks", new { location_id = location.Id, title = "Котел", zone_scope = "CUSTOM_PLACE", place_text = new string('я', 61) }, Ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await owner.PostAsJsonAsync("/tasks", new { location_id = location.Id, title = "Котел", zone_scope = "CUSTOM_PLACE" }, Ct)).StatusCode);

        var boiler = await CreateAsync(owner, new { location_id = location.Id, title = "Котел", zone_scope = "CUSTOM_PLACE", place_text = "Біля котла в підвалі" });
        Assert.Equal("Біля котла в підвалі", boiler.GetProperty("place_text").GetString());
        Assert.Equal(0, boiler.GetProperty("zones").GetArrayLength());
        foreach (var zone in location.Zones)
        {
            Assert.Contains("Котел", Titles(await owner.GetFromJsonAsync<JsonElement>($"/tasks/today?zone_id={zone}", Ct)));
        }

        Assert.Equal(["Біля котла в підвалі"], (await owner.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}/places", Ct)).EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(["Котел"], Titles(await owner.GetFromJsonAsync<JsonElement>($"/tasks?location_id={location.Id}&custom_place=true", Ct)));
    }

    [Fact]
    public async Task Today_filter_by_room_takes_zones_groups_and_whole_location()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var (kitchen, bedroom) = (location.Zones[0], location.Zones[1]);
        var group = await (await owner.PostAsJsonAsync($"/locations/{location.Id}/zone-groups", new { name = "Мокрі", zone_ids = (Guid[])[kitchen] }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);

        await CreateAsync(owner, new { location_id = location.Id, title = "Посуд", zone_scope = "ZONES", zone_ids = (Guid[])[kitchen] });
        await CreateAsync(owner, new { location_id = location.Id, title = "Підлога", zone_scope = "ZONE_GROUP", zone_group_id = Id(group) });
        await CreateAsync(owner, new { location_id = location.Id, title = "Провітрити", scope_label = "Всюди" });
        await CreateAsync(owner, new { location_id = location.Id, title = "Ліжко", zone_scope = "ZONES", zone_ids = (Guid[])[bedroom] });
        await CreateAsync(owner, new { location_id = location.Id, title = "Завтра", due_preset = "TOMORROW" });

        Assert.Equal(["Посуд", "Підлога", "Провітрити"], Titles(await owner.GetFromJsonAsync<JsonElement>($"/tasks/today?zone_id={kitchen}", Ct)));
        Assert.Equal(["Провітрити", "Ліжко"], Titles(await owner.GetFromJsonAsync<JsonElement>($"/tasks/today?zone_id={bedroom}", Ct)));
        Assert.Equal(["Завтра"], Titles(await owner.GetFromJsonAsync<JsonElement>($"/tasks?location_id={location.Id}&due=TOMORROW", Ct)));

        // Видалена кімната: її справи переходять на всю локацію.
        await owner.DeleteAsync($"/locations/{location.Id}/zones/{bedroom}", Ct);
        var bed = (await owner.GetFromJsonAsync<JsonElement>($"/tasks?location_id={location.Id}", Ct)).EnumerateArray().Single(t => t.GetProperty("title").GetString() == "Ліжко");
        Assert.Equal("LOCATION", bed.GetProperty("zone_scope").GetString());
    }

    [Fact]
    public async Task Completing_a_recurring_task_moves_it_to_the_next_date_and_undo_restores_it()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var member = await MemberAsync(location.Id, LocationRole.Member);
        var viewer = await MemberAsync(location.Id, LocationRole.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/tasks", new { location_id = location.Id, title = "Спільна" }, Ct)).StatusCode);

        var task = await CreateAsync(owner, new
        {
            location_id = location.Id,
            title = "Полити квіти",
            type = "RECURRING",
            schedule_type = "DAILY",
            schedule_interval = 3,
            due_preset = "TODAY",
            due_time = "09:00",
            steps = (string[])["Кухня", "Балкон"],
        });
        var id = Id(task);
        var firstDue = task.GetProperty("due_at").GetDateTimeOffset();
        var detail = await owner.GetFromJsonAsync<JsonElement>($"/tasks/{id}", Ct);
        Assert.Equal(5, detail.GetProperty("next_occurrences").GetArrayLength());
        Assert.Equal("FREQ=DAILY;INTERVAL=3", detail.GetProperty("recurrence_rule").GetString());

        var step = task.GetProperty("steps")[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await member.PatchAsJsonAsync($"/task-steps/{step}", new { is_done = true }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PatchAsJsonAsync($"/task-steps/{step}", new { title = "Інше" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PatchAsync($"/tasks/{id}/complete", null, Ct)).StatusCode);

        var done = await (await member.PatchAsync($"/tasks/{id}/complete", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("DONE", done.GetProperty("status").GetString());
        Assert.Equal(firstDue.AddDays(3), done.GetProperty("due_at").GetDateTimeOffset());
        Assert.Equal(HttpStatusCode.Conflict, (await member.PatchAsync($"/tasks/{id}/complete", null, Ct)).StatusCode);

        var undone = await (await member.PatchAsync($"/tasks/{id}/uncomplete", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("TODO", undone.GetProperty("status").GetString());
        Assert.Equal(firstDue, undone.GetProperty("due_at").GetDateTimeOffset());

        // Виконали знову, а коли настав наступний повтор, задача відкриває справу й скидає підпункти.
        await member.PatchAsync($"/tasks/{id}/complete", null, Ct);
        await DbAsync(db => db.Tasks.IgnoreQueryFilters().Where(t => t.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ReopensAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));
        var scheduler = await api.Services.GetRequiredService<ISchedulerFactory>().GetScheduler(Ct);
        await scheduler.TriggerJob(new JobKey("TaskRecurrenceJob"), Ct);
        var reopened = await WaitAsync(async () =>
        {
            var t = await owner.GetFromJsonAsync<JsonElement>($"/tasks/{id}", Ct);
            return t.GetProperty("status").GetString() == "TODO" ? t : (JsonElement?)null;
        });
        Assert.Equal(firstDue.AddDays(3), reopened.GetProperty("due_at").GetDateTimeOffset());
        Assert.All(reopened.GetProperty("steps").EnumerateArray(), s => Assert.False(s.GetProperty("is_done").GetBoolean()));

        var history = await owner.GetFromJsonAsync<JsonElement>($"/tasks/{id}/activity", Ct);
        Assert.Equal(["COMPLETED", "REOPENED", "COMPLETED", "CREATED"], history.EnumerateArray().Select(a => a.GetProperty("action").GetString()));
    }

    [Fact]
    public async Task Per_zone_completion_closes_the_task_when_all_rooms_are_done()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var task = await CreateAsync(owner, new
        {
            location_id = location.Id,
            title = "Прибирання",
            zone_scope = "ZONES",
            zone_ids = (Guid[])[location.Zones[0], location.Zones[1]],
            per_zone_completion = true,
        });

        var first = await (await owner.PatchAsync($"/tasks/{Id(task)}/zones/{location.Zones[0]}/complete", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("TODO", first.GetProperty("status").GetString());
        var all = await (await owner.PatchAsync($"/tasks/{Id(task)}/zones/{location.Zones[1]}/complete", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("DONE", all.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Each_rule_needs_every_assignee_and_rotation_passes_the_task_on()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var (olya, olyaId) = await MemberWithIdAsync(location.Id, LocationRole.Member);
        var (ihor, ihorId) = await MemberWithIdAsync(location.Id, LocationRole.Member);
        var (viewer, viewerId) = await MemberWithIdAsync(location.Id, LocationRole.Viewer);

        var task = await CreateAsync(owner, new { location_id = location.Id, title = "Сміття", visibility = "ASSIGNEES", type = "RECURRING", schedule_type = "DAILY" });
        var id = Id(task);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PatchAsJsonAsync($"/tasks/{id}/assign", new { assignee_mode = "USERS", user_ids = (Guid[])[viewerId] }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await olya.GetAsync($"/tasks/{id}", Ct)).StatusCode);

        var assigned = await (await owner.PatchAsJsonAsync($"/tasks/{id}/assign",
            new { assignee_mode = "USERS", user_ids = (Guid[])[olyaId, ihorId], completion_rule = "EACH", rotate_assignees = true }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("ROTATE", assigned.GetProperty("assignee_order").GetString());
        Assert.Equal(olyaId, assigned.GetProperty("current_assignee_id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await olya.GetAsync($"/tasks/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"/tasks/{id}", Ct)).StatusCode);
        Assert.Equal(["Сміття"], Titles(await olya.GetFromJsonAsync<JsonElement>("/tasks?assigned_to=me", Ct)));
        Assert.Empty(Titles(await ihor.GetFromJsonAsync<JsonElement>("/tasks?assigned_to=me", Ct)));

        var half = await (await olya.PatchAsync($"/tasks/{id}/complete", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("TODO", half.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PatchAsync($"/tasks/{id}/complete", null, Ct)).StatusCode);

        var done = await (await ihor.PatchAsync($"/tasks/{id}/complete", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("DONE", done.GetProperty("status").GetString());
        Assert.Equal(ihorId, done.GetProperty("current_assignee_id").GetGuid());
    }

    [Fact]
    public async Task Drum_spin_is_recorded_with_attempt_number_author_result_and_confirmation()
    {
        var (owner, location) = await OwnerWithLocationAsync();
        var (_, olyaId) = await MemberWithIdAsync(location.Id, LocationRole.Member);
        var (_, ihorId) = await MemberWithIdAsync(location.Id, LocationRole.Member);
        var (member, _) = await MemberWithIdAsync(location.Id, LocationRole.Member);
        var task = await CreateAsync(owner, new { location_id = location.Id, title = "Посуд" });
        var id = Id(task);

        var assigned = await (await owner.PatchAsJsonAsync($"/tasks/{id}/assign",
            new { assignee_mode = "USERS", user_ids = (Guid[])[olyaId, ihorId], assignee_order = "RANDOM" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var first = assigned.GetProperty("current_assignee_id").GetGuid();
        Assert.Contains(first, (Guid[])[olyaId, ihorId]);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/tasks/{id}/draw", null, Ct)).StatusCode);

        var again = await (await owner.PostAsync($"/tasks/{id}/draw", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(2, again.GetProperty("attempt_no").GetInt32());
        Assert.NotEqual(first, again.GetProperty("result_user_id").GetGuid());
        Assert.Equal(2, again.GetProperty("candidates").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync($"/tasks/{id}/draw/{Id(again)}/confirm", null, Ct)).StatusCode);

        var history = await member.GetFromJsonAsync<JsonElement>($"/tasks/{id}/draws", Ct);
        var spins = history.GetProperty("spins").EnumerateArray().ToList();
        Assert.Equal(["CONFIRMED", "RESPUN"], spins.Select(s => s.GetProperty("status").GetString()));
        Assert.All(spins, s => Assert.False(s.GetProperty("spun_by").ValueKind == JsonValueKind.Null));
        Assert.False(spins[0].GetProperty("confirmed_by").ValueKind == JsonValueKind.Null);
        var winner = again.GetProperty("result_user_id").GetGuid();
        var stat = history.GetProperty("stats").EnumerateArray().Single(x => x.GetProperty("user_id").GetGuid() == winner);
        Assert.Equal(1, stat.GetProperty("wins").GetInt32());
    }

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> probe)
        where T : struct
    {
        for (var i = 0; i < 100; i++)
        {
            if (await probe() is { } value)
            {
                return value;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException();
    }

    private static Guid Id(JsonElement e) => e.GetProperty("id").GetGuid();

    private static string?[] Titles(JsonElement tasks) => [.. tasks.EnumerateArray().Select(t => t.GetProperty("title").GetString())];

    private static async Task<JsonElement> CreateAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/tasks", body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private async Task<(HttpClient Client, (Guid Id, Guid[] Zones) Location)> OwnerWithLocationAsync()
    {
        var (client, _) = await UserAsync();
        var location = await (await client.PostAsJsonAsync("/locations", new { name = "Квартира", template = "APARTMENT" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (client, (Id(location), [.. location.GetProperty("zones").EnumerateArray().Select(Id)]));
    }

    private async Task<HttpClient> MemberAsync(Guid locationId, LocationRole role) => (await MemberWithIdAsync(locationId, role)).Client;

    private async Task<(HttpClient Client, Guid Id)> MemberWithIdAsync(Guid locationId, LocationRole role)
    {
        var (client, id) = await UserAsync();
        await DbAsync(db =>
        {
            db.LocationMembers.Add(new LocationMember { LocationId = locationId, UserId = id, Role = role, JoinedAt = DateTimeOffset.UtcNow });
            return db.SaveChangesAsync(Ct);
        });
        return (client, id);
    }

    private async Task<(HttpClient Client, Guid Id)> UserAsync()
    {
        var subject = Guid.NewGuid().ToString("N");
        var email = $"{subject}@example.com";
        var client = api.CreateClient();
        var tokens = await FakeGoogle.SignInAsync(client, subject, email);
        var id = await DbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        return (client.As(tokens), id);
    }

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    public void Dispose() => api.Dispose();
}
