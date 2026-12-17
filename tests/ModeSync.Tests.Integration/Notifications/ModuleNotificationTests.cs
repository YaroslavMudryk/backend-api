using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Jobs;
using ModeSync.Tests.Integration.Api;
using Quartz;

namespace ModeSync.Tests.Integration.Notifications;

/// <summary>Сповіщення, які надсилають модулі: кому, без автора дії і з фільтром «лише моє».</summary>
public sealed class ModuleNotificationTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "modnotify_" + Guid.NewGuid().ToString("N")[..10]);

    private static readonly string[] Days = ["Субота", "Неділя"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tasks_notify_assignees_turns_completion_and_overdue_once()
    {
        var home = await Household.CreateAsync(api);
        var (olya, olyaId) = await home.MemberAsync(LocationRole.Member, "olya");
        var (_, ihorId) = await home.MemberAsync(LocationRole.Member, "ihor");
        var task = await IdAsync(await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Винести сміття" }, Ct));

        (await home.Owner.PatchAsJsonAsync($"/tasks/{task}/assign", new { assignee_mode = "USERS", user_ids = (Guid[])[olyaId, ihorId], assignee_order = "ROTATE" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(new[] { ihorId, olyaId }.Order(), (await TypesAsync(home, "task.assigned")).Order());

        (await olya.PatchAsync($"/tasks/{task}/complete", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(new[] { home.OwnerId, ihorId }.Order(), (await TypesAsync(home, "task.completed_by_other")).Order());
        Assert.DoesNotContain(olyaId, await TypesAsync(home, "task.completed_by_other"));

        var overdue = await IdAsync(await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Оплатити інтернет" }, Ct));
        await home.DbAsync(db => db.Tasks.IgnoreQueryFilters().Where(t => t.Id == overdue).ExecuteUpdateAsync(s => s.SetProperty(t => t.DueAt, DateTimeOffset.UtcNow.AddHours(-1)), Ct));
        await RunJobAsync(nameof(TaskOverdueJob));
        await RunJobAsync(nameof(TaskOverdueJob));
        Assert.Equal([home.OwnerId], await TypesAsync(home, "task.overdue"));
    }

    [Fact]
    public async Task Rotation_tells_the_next_person_it_is_their_turn()
    {
        var home = await Household.CreateAsync(api);
        var (olya, olyaId) = await home.MemberAsync(LocationRole.Member, "olya");
        var (_, ihorId) = await home.MemberAsync(LocationRole.Member, "ihor");
        var task = await IdAsync(await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Полити квіти", type = "RECURRING", schedule_type = "DAILY" }, Ct));
        (await home.Owner.PatchAsJsonAsync($"/tasks/{task}/assign", new { assignee_mode = "USERS", user_ids = (Guid[])[olyaId, ihorId], assignee_order = "ROTATE" }, Ct)).EnsureSuccessStatusCode();

        (await olya.PatchAsync($"/tasks/{task}/complete", null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal([ihorId], await TypesAsync(home, "task.my_turn"));
    }

    [Fact]
    public async Task Only_mine_hides_purchases_on_lists_I_am_not_responsible_for()
    {
        var home = await Household.CreateAsync(api);
        var (olya, olyaId) = await home.MemberAsync(LocationRole.Member, "olya");
        var list = await IdAsync(await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/shopping-lists", new { title = "На вихідні", assignee_user_ids = (Guid[])[olyaId] }, Ct));
        Assert.Equal([olyaId], await TypesAsync(home, "shopping.assigned"));

        var items = await (await home.Owner.PostAsJsonAsync($"/shopping-lists/{list}/items", new { items = new[] { new { name = "Молоко" }, new { name = "Хліб" } } }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        (await olya.PatchAsJsonAsync($"/shopping-items/{items[0].GetProperty("id").GetGuid()}", new { is_bought = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([home.OwnerId], await TypesAsync(home, "shopping.item_bought"));

        (await home.Owner.PatchAsJsonAsync("/me/notification-settings", new { only_mine = true }, Ct)).EnsureSuccessStatusCode();
        Assert.True((await home.Owner.GetFromJsonAsync<JsonElement>("/me/notification-settings", Ct)).GetProperty("only_mine").GetBoolean());
        await home.DbAsync(db => db.Notifications.Where(n => n.TypeKey == "shopping.item_bought").ExecuteDeleteAsync(Ct));
        (await olya.PatchAsJsonAsync($"/shopping-items/{items[1].GetProperty("id").GetGuid()}", new { is_bought = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty(await TypesAsync(home, "shopping.item_bought"));
    }

    [Fact]
    public async Task Announcements_polls_comments_and_events_reach_the_others()
    {
        var home = await Household.CreateAsync(api);
        var (olya, olyaId) = await home.MemberAsync(LocationRole.Member, "olya");
        await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Сантехнік у суботу", is_important = true }, Ct);
        Assert.Equal([olyaId], await TypesAsync(home, "announcement.important"));

        var poll = await IdAsync(await olya.PostAsJsonAsync($"/locations/{home.Location}/polls", new { question = "Коли на дачу?", options = Days }, Ct));
        Assert.Equal([home.OwnerId], await TypesAsync(home, "poll.created"));
        (await olya.PostAsync($"/polls/{poll}/close", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([home.OwnerId], await TypesAsync(home, "poll.result"));

        var task = await IdAsync(await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Купити лампочки" }, Ct));
        (await olya.PostAsJsonAsync($"/tasks/{task}/comments", new { body = "Які саме?" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([home.OwnerId], await TypesAsync(home, "comment.created"));

        var e = await IdAsync(await home.Owner.PostAsJsonAsync("/events", new { title = "Збори", starts_at = DateTimeOffset.UtcNow.AddDays(1), location_id = home.Location }, Ct));
        (await home.Owner.PatchAsJsonAsync($"/events/{e}", new { starts_at = DateTimeOffset.UtcNow.AddDays(2) }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([olyaId], await TypesAsync(home, "event.changed"));
    }

    [Fact]
    public async Task Debts_power_and_sharing_notify_the_other_side()
    {
        var home = await Household.CreateAsync(api);
        var (olya, olyaId) = await home.MemberAsync(LocationRole.Member, "olya");
        var contact = await IdAsync(await home.Owner.PostAsJsonAsync("/contacts", new { name = "Оля", linked_user_id = olyaId }, Ct));
        var debt = await IdAsync(await home.Owner.PostAsJsonAsync("/debts", new { contact_id = contact, direction = "OWES_ME", amount = 500, currency = "UAH" }, Ct));
        Assert.Equal([olyaId], await TypesAsync(home, "debt.created"));
        (await olya.PostAsJsonAsync($"/debts/{debt}/payments", new { amount = 500 }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([home.OwnerId], [.. await TypesAsync(home, "debt.payment_pending"), .. await TypesAsync(home, "debt.repaid")]);

        await olya.PatchAsJsonAsync($"/locations/{home.Location}/state", new { power_state = "ON" }, Ct);
        await home.DbAsync(db => db.Notifications.Where(n => n.TypeKey == "power.state_changed").ExecuteDeleteAsync(Ct));
        (await olya.PatchAsJsonAsync($"/locations/{home.Location}/state", new { power_state = "OFF" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([home.OwnerId], await TypesAsync(home, "power.state_changed"));

        var (stranger, strangerId) = await Household.UserAsync(api, "stranger");
        var invite = await IdAsync(await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/invites", new { user_id = strangerId, role = "MEMBER" }, Ct));
        Assert.Equal([strangerId], await TypesAsync(home, "sharing.invited"));
        (await stranger.PostAsync($"/invites/{invite}/accept", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(new[] { home.OwnerId, olyaId }.Order(), (await TypesAsync(home, "sharing.member_joined")).Order());
        (await home.Owner.PatchAsJsonAsync($"/locations/{home.Location}/members/{strangerId}", new { role = "EDITOR" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal([strangerId], await TypesAsync(home, "sharing.role_changed"));
    }

    public void Dispose() => api.Dispose();

    private static async Task<Guid> IdAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static Task<List<Guid>> TypesAsync(Household home, string type) =>
        home.DbAsync(db => db.Notifications.Where(n => n.TypeKey == type).Select(n => n.UserId).ToListAsync(Ct));

    /// <summary>Запускає фонову задачу й чекає, поки завершиться ще один її запуск.</summary>
    private async Task RunJobAsync(string name)
    {
        var done = await RunsAsync(name);
        var scheduler = await api.Services.GetRequiredService<ISchedulerFactory>().GetScheduler(Ct);
        await scheduler.TriggerJob(new JobKey(name), Ct);
        for (var i = 0; i < 100 && await RunsAsync(name) == done; i++)
        {
            await Task.Delay(100, Ct);
        }
    }

    private async Task<int> RunsAsync(string name)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSync.Infrastructure.Persistence.ModeSyncDbContext>();
        return await db.JobRuns.CountAsync(r => r.JobKey == name && r.Status != ModeSync.Domain.Jobs.JobRunStatus.Running, Ct);
    }
}
