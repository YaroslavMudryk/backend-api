using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Notifications;

/// <remarks>
/// Фонова DeliverySendJob тестового API може встигнути надіслати доставку (або пропустити push без токена)
/// раніше за перевірку, тож «рішення надіслати» — це PENDING, SENT або пропуск через відсутній токен.
/// </remarks>
public sealed class NotificationTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "notify_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Unsubscribe_link_turns_off_email_for_that_type_without_signing_in()
    {
        var (_, userId) = await Household.UserAsync(api, "unsub");
        var secret = api.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Auth:Jwt:SigningKey"]!;
        var token = UnsubscribeToken.Create(secret, userId, "poll.created");
        var mail = EmailTemplates.Render("a@b.c", "poll.created", "uk", "Голосування", null, $"https://api.example/unsubscribe/{token}");
        Assert.Contains(token, mail.Html, StringComparison.Ordinal);
        var anonymous = api.CreateClient();

        var page = await anonymous.GetAsync($"/unsubscribe/{token}", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("<form method=\"post\">", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await WithDbAsync(db => db.NotificationPreferences.SingleOrDefaultAsync(p => p.UserId == userId && p.TypeKey == "poll.created", Ct)));

        var done = await anonymous.PostAsync($"/unsubscribe/{token}", null, Ct);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var pref = await WithDbAsync(db => db.NotificationPreferences.SingleAsync(p => p.UserId == userId && p.TypeKey == "poll.created", Ct));
        Assert.DoesNotContain(NotificationChannels.Email, pref.Channels!);
        Assert.NotEmpty(pref.Channels!);

        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync($"/unsubscribe/{token[..^2]}xx", null, Ct)).StatusCode);
        var mandatory = UnsubscribeToken.Create(secret, userId, NotificationCatalog.NewSignIn);
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync($"/unsubscribe/{mandatory}", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Mandatory_type_cannot_be_turned_off()
    {
        var (me, _) = await Household.UserAsync(api, "mandatory");

        var response = await me.PutAsJsonAsync("/me/notification-preferences", new { type_key = NotificationCatalog.NewSignIn, channels = Array.Empty<string>() }, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var system = (await me.GetFromJsonAsync<JsonElement>("/me/notification-settings", Ct)).GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("group").GetString() == "SYSTEM");
        Assert.True(system.GetProperty("types").EnumerateArray().Single(t => t.GetProperty("key").GetString() == NotificationCatalog.NewSignIn).GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Hourly_digest_joins_five_events_into_one_message_and_the_center_still_has_all_five()
    {
        var (me, userId) = await Household.UserAsync(api, "digest");
        await me.PutAsJsonAsync("/me/notification-preferences", new { type_key = "poll.created", delivery = "HOURLY_DIGEST" }, Ct);
        var now = DateTimeOffset.UtcNow;
        await WithDbAsync(async db =>
        {
            for (var i = 1; i <= 5; i++)
            {
                await Notifier.PublishAsync(db, new NotificationDraft("poll.created", $"Голосування {i}"), [new(userId)], now.AddSeconds(i), Ct);
            }

            await NotificationDigest.RunAsync(db, now.AddHours(1).AddMinutes(1), Ct);
        });

        var digests = await WithDbAsync(db => db.NotificationDeliveries.Where(d => d.UserId == userId && (d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Sent || d.Error == "no_token") && d.Channel == NotificationChannels.Push).ToListAsync(Ct));
        var digest = Assert.Single(digests);
        Assert.Equal("5 сповіщень", digest.Title);
        Assert.Equal(5, digest.Body!.Split('\n').Length);
        Assert.Equal(5, (await me.GetFromJsonAsync<JsonElement>("/notifications", Ct)).GetArrayLength());
    }

    [Fact]
    public async Task Center_shows_everything_even_with_push_off_and_pause_ends_with_one_summary()
    {
        var (me, userId) = await Household.UserAsync(api, "pause");
        await me.PutAsJsonAsync("/me/notification-preferences", new { group = "SOCIAL", channels = Array.Empty<string>() }, Ct);
        await me.PostAsJsonAsync("/me/notification-pause", new { mode = "HOUR" }, Ct);
        var now = DateTimeOffset.UtcNow;
        await WithDbAsync(async db =>
        {
            await Notifier.PublishAsync(db, new NotificationDraft("poll.created", "Куди їдемо?"), [new(userId)], now, Ct);
            await Notifier.PublishAsync(db, new NotificationDraft("task.assigned", "Винести сміття"), [new(userId)], now, Ct);
            await Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.AlertStarted, "Тривога"), [new(userId)], now, Ct);
        });

        var pending = await WithDbAsync(db => db.NotificationDeliveries.Where(d => d.UserId == userId && (d.Status == DeliveryStatus.Pending || d.Status == DeliveryStatus.Sent || d.Error == "no_token"))
            .Join(db.Notifications, d => d.NotificationId, n => n.Id, (d, n) => n.TypeKey).Distinct().ToListAsync(Ct));
        Assert.Equal([NotificationCatalog.AlertStarted], pending);
        Assert.Equal(3, (await me.GetFromJsonAsync<JsonElement>("/notifications", Ct)).GetArrayLength());

        await me.DeleteAsync("/me/notification-pause", Ct);
        await WithDbAsync(db => NotificationDigest.RunAsync(db, DateTimeOffset.UtcNow.AddSeconds(1), Ct));

        var summary = (await me.GetFromJsonAsync<JsonElement>("/notifications", Ct))[0];
        Assert.Equal(("Поки ви були на паузі: 1 сповіщень", NotificationCatalog.PauseSummary), (summary.GetProperty("title").GetString(), summary.GetProperty("type_key").GetString()));
    }

    [Fact]
    public async Task Same_event_for_two_locations_of_one_user_is_one_notification_listing_both()
    {
        var home = await Household.CreateAsync(api);
        var dacha = (await (await home.Owner.PostAsJsonAsync("/locations", new { name = "Дача", template = "EMPTY" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var draft = new NotificationDraft(NotificationCatalog.AlertStarted, "@notify.alert_started", DedupKey: "alert.started:27", ListLocations: true);
        await WithDbAsync(async db =>
        {
            await Notifier.PublishAsync(db, draft, [new(home.OwnerId, home.Location), new(home.OwnerId, dacha)], DateTimeOffset.UtcNow, Ct);
            await Notifier.PublishAsync(db, draft, [new(home.OwnerId, dacha)], DateTimeOffset.UtcNow.AddSeconds(10), Ct);
        });

        var only = Assert.Single((await home.Owner.GetFromJsonAsync<JsonElement>("/notifications", Ct)).EnumerateArray());
        Assert.Equal("Повітряна тривога: Квартира, Дача", only.GetProperty("title").GetString());
    }

    private async Task<T> WithDbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    private Task WithDbAsync(Func<ModeSyncDbContext, Task> action) => WithDbAsync(async db => { await action(db); return 0; });

    public void Dispose() => api.Dispose();
}
