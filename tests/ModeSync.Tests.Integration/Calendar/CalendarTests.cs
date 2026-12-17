using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Calendar;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Reminders;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Calendar;

public sealed class CalendarTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "calendar_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reminders_follow_the_event_time_and_default_to_the_users_set()
    {
        var (me, _) = await Household.UserAsync(api, "cal");
        var starts = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(10), TimeSpan.Zero);
        var created = await Json(await me.PostAsJsonAsync("/events", new { title = "Лікар", starts_at = starts }, Ct));
        Assert.Equal([starts.AddDays(-1), starts.AddHours(-1)], created.GetProperty("reminders").EnumerateArray().Select(r => r.GetProperty("remind_at").GetDateTimeOffset()));

        var moved = await Json(await me.PatchAsJsonAsync($"/events/{created.GetProperty("id").GetGuid()}", new { starts_at = starts.AddHours(2) }, Ct));
        Assert.Equal(starts.AddHours(1), moved.GetProperty("reminders")[1].GetProperty("remind_at").GetDateTimeOffset());

        await me.DeleteAsync($"/events/{created.GetProperty("id").GetGuid()}", Ct);
        Assert.Empty((await me.GetFromJsonAsync<JsonElement>("/reminders", Ct)).EnumerateArray());
    }

    [Fact]
    public async Task Task_with_a_due_date_gets_the_default_reminder_and_shows_in_the_calendar()
    {
        var home = await Household.CreateAsync(api);
        await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Оплатити інтернет", due_preset = "TOMORROW" }, Ct);
        await home.Owner.PostAsJsonAsync("/events", new { title = "Тренування", starts_at = DateTimeOffset.UtcNow.AddDays(1), recurrence_rule = "FREQ=DAILY", location_id = home.Location, reminders = Array.Empty<object>() }, Ct);

        var reminder = (await home.Owner.GetFromJsonAsync<JsonElement>("/reminders", Ct)).EnumerateArray().Single();
        Assert.Equal(("TASK", 60), (reminder.GetProperty("target_type").GetString(), reminder.GetProperty("offset_minutes").GetInt32()));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var items = (await home.Owner.GetFromJsonAsync<JsonElement>($"/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(6):yyyy-MM-dd}", Ct)).EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("kind").GetString() == "task");
        Assert.InRange(items.Count(i => i.GetProperty("kind").GetString() == "event"), 5, 7);
    }

    [Fact]
    public async Task Due_reminder_is_sent_once_even_when_two_nodes_dispatch_at_the_same_time()
    {
        var (me, userId) = await Household.UserAsync(api, "nodes");
        var at = DateTimeOffset.UtcNow.AddMinutes(1);
        await me.PostAsJsonAsync("/reminders", new { title = "Вимкнути духовку", remind_at = at }, Ct);

        await using var a = api.Services.CreateAsyncScope();
        await using var b = api.Services.CreateAsyncScope();
        var sent = await Task.WhenAll(
            ReminderDispatcher.DispatchAsync(a.ServiceProvider.GetRequiredService<ModeSyncDbContext>(), at.AddSeconds(30), Ct),
            ReminderDispatcher.DispatchAsync(b.ServiceProvider.GetRequiredService<ModeSyncDbContext>(), at.AddSeconds(30), Ct));

        Assert.Equal(1, sent.Sum());
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        Assert.Equal("Вимкнути духовку", (await db.Notifications.SingleAsync(n => n.UserId == userId, Ct)).Title);
        Assert.Equal(ReminderStatus.Sent, (await db.Reminders.SingleAsync(r => r.UserId == userId, Ct)).Status);
    }

    [Fact]
    public async Task Changing_one_occurrence_leaves_the_rest_and_this_and_following_starts_a_new_series()
    {
        var (me, _) = await Household.UserAsync(api, "series");
        var starts = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(10), TimeSpan.Zero);
        var id = (await Json(await me.PostAsJsonAsync("/events", new { title = "Біг", starts_at = starts, recurrence_rule = "FREQ=DAILY" }, Ct))).GetProperty("id").GetGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        async Task<List<(string Title, DateTimeOffset At)>> Week() => [.. (await me.GetFromJsonAsync<JsonElement>($"/calendar?from={today:yyyy-MM-dd}&to={today.AddDays(7):yyyy-MM-dd}", Ct))
            .EnumerateArray().Select(i => (i.GetProperty("title").GetString()!, i.GetProperty("starts_at").GetDateTimeOffset())).OrderBy(i => i.Item2)];
        var days = (await Week()).Select(i => i.At).ToList();
        string At(int n) => Uri.EscapeDataString(days[n].ToString("O"));

        await Json(await me.PatchAsJsonAsync($"/events/{id}?scope=THIS&occurrence={At(2)}", new { title = "Басейн", starts_at = days[2].AddHours(2) }, Ct));
        var week = await Week();
        Assert.Equal(days.Count, week.Count);
        Assert.Equal(("Басейн", days[2].AddHours(2)), week[2]);
        Assert.All(week.Where((_, n) => n != 2), i => Assert.Equal("Біг", i.Title));

        (await me.DeleteAsync($"/events/{id}?scope=THIS_AND_FOLLOWING&occurrence={At(5)}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(5, (await Week()).Count);

        await Json(await me.PatchAsJsonAsync($"/events/{id}?scope=THIS_AND_FOLLOWING&occurrence={At(1)}", new { title = "Ранковий біг" }, Ct));
        Assert.Equal(["Біг", "Ранковий біг", "Басейн", "Ранковий біг", "Ранковий біг"], (await Week()).Select(i => i.Title));

        Assert.Equal(422, (int)(await me.PatchAsJsonAsync($"/events/{id}?scope=THIS&occurrence={Uri.EscapeDataString(days[0].AddMinutes(1).ToString("O"))}", new { title = "x" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Condition_reminder_fires_once_when_the_power_comes_back()
    {
        var home = await Household.CreateAsync(api);
        await home.Owner.PatchAsJsonAsync($"/locations/{home.Location}/state", new { power_state = "OFF" }, Ct);
        var reminder = await Json(await home.Owner.PostAsJsonAsync("/reminders", new { title = "Увімкнути пральку", trigger_type = "CONDITION", condition = $"power_state=ON@{home.Location}" }, Ct));
        Assert.Equal(JsonValueKind.Null, reminder.GetProperty("remind_at").ValueKind);
        Assert.Equal(422, (int)(await home.Owner.PostAsJsonAsync("/reminders", new { trigger_type = "CONDITION", condition = $"power_state=ON@{Guid.NewGuid()}" }, Ct)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        async Task<int> Sent() => await db.Notifications.CountAsync(n => n.Title == "Увімкнути пральку", Ct);
        await ReminderDispatcher.DispatchAsync(db, DateTimeOffset.UtcNow, Ct);
        Assert.Equal(0, await Sent());

        foreach (var state in (string[])["ON", "OFF", "ON"])
        {
            (await home.Owner.PatchAsJsonAsync($"/locations/{home.Location}/state", new { power_state = state }, Ct)).EnsureSuccessStatusCode();
            await ReminderDispatcher.DispatchAsync(db, DateTimeOffset.UtcNow.AddSeconds(1), Ct);
        }

        Assert.Equal(1, await Sent());
        Assert.Equal("Світло з'явилося · " + (await db.Locations.SingleAsync(l => l.Id == home.Location, Ct)).Name, (await db.Notifications.SingleAsync(n => n.Title == "Увімкнути пральку", Ct)).Body);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public void Dispose() => api.Dispose();
}
