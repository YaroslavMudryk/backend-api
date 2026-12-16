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
            ReminderDispatcher.DispatchAsync(a.ServiceProvider.GetRequiredService<ModeSyncDbContext>(), at.AddSeconds(30), null, Ct),
            ReminderDispatcher.DispatchAsync(b.ServiceProvider.GetRequiredService<ModeSyncDbContext>(), at.AddSeconds(30), null, Ct));

        Assert.Equal(1, sent.Sum());
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        Assert.Equal("Вимкнути духовку", (await db.Notifications.SingleAsync(n => n.UserId == userId, Ct)).Title);
        Assert.Equal(ReminderStatus.Sent, (await db.Reminders.SingleAsync(r => r.UserId == userId, Ct)).Status);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    public void Dispose() => api.Dispose();
}
