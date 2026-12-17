using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;
using StackExchange.Redis;

namespace ModeSync.Tests.Integration.Notifications;

public sealed class DeliveryTests : IDisposable
{
    private readonly FakePush push = new();
    private readonly FakeEmail email = new();
    private readonly ApiFactory api;

    public DeliveryTests(Containers containers) => api = new(containers, "delivery_" + Guid.NewGuid().ToString("N")[..10])
    {
        TestServices = s => s.AddSingleton<IPushSender>(push).AddSingleton<IEmailSender>(email),
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_devices_with_different_profiles_get_different_pushes_but_the_center_has_everything()
    {
        var subject = "devices" + Guid.NewGuid().ToString("N")[..8];
        var phone = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com"));
        var web = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com"));
        var userId = (await phone.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("id").GetGuid();
        await phone.PutAsJsonAsync("/me/sessions/current/push-token", new { platform = "ANDROID", token = "phone-token" }, Ct);
        await web.PutAsJsonAsync("/me/sessions/current/push-token", new { platform = "WEB", token = "web-token" }, Ct);
        await phone.PostAsJsonAsync($"/notification-presets/{NotificationCatalog.Presets[1].Id}/apply", new { scope = "DEVICE" }, Ct);
        var groups = Enum.GetNames<NotificationGroup>().ToDictionary(g => g.ToUpperInvariant(), _ => false);
        await web.PatchAsJsonAsync("/me/sessions/current/notification-profile", new { groups, types = new Dictionary<string, bool> { ["announcement.created"] = true } }, Ct);

        await WithDbAsync(async db =>
        {
            await Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.AlertStarted, "Тривога"), [new(userId)], DateTimeOffset.UtcNow, Ct);
            await Notifier.PublishAsync(db, new NotificationDraft("announcement.created", "Збори в суботу"), [new(userId)], DateTimeOffset.UtcNow, Ct);
            await SendAsync(db);
        });

        Assert.Equal(["phone-token: Тривога", "web-token: Збори в суботу"], push.Sent.Order());
        Assert.Equal(2, (await web.GetFromJsonAsync<JsonElement>("/notifications", Ct)).GetArrayLength());
        var webProfile = await web.GetFromJsonAsync<JsonElement>("/me/sessions/current/notification-profile", Ct);
        Assert.Equal("PARTIAL", webProfile.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("group").GetString() == "SOCIAL").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Invalid_token_is_removed_and_the_failure_shows_in_delivery_stats()
    {
        var (me, userId) = await Household.UserAsync(api, "dead");
        await me.PutAsJsonAsync("/me/sessions/current/push-token", new { platform = "IOS", token = "dead-token" }, Ct);
        push.Invalid.Add("dead-token");

        await WithDbAsync(async db =>
        {
            await Notifier.PublishAsync(db, new NotificationDraft("task.assigned", "Винести сміття"), [new(userId)], DateTimeOffset.UtcNow, Ct);
            await SendAsync(db);
        });

        Assert.Empty(await WithDbAsync(db => db.DeviceTokens.Where(t => t.UserId == userId).ToListAsync(Ct)));
        var delivery = await WithDbAsync(db => db.NotificationDeliveries.SingleAsync(d => d.UserId == userId && d.Channel == NotificationChannels.Push, Ct));
        Assert.Equal((DeliveryStatus.Failed, "fcm 404"), (delivery.Status, delivery.Error));
    }

    [Fact]
    public async Task Email_is_rendered_in_the_users_language()
    {
        var (me, userId) = await Household.UserAsync(api, "english");
        await me.PatchAsJsonAsync("/me", new { language = "en" }, Ct);

        await WithDbAsync(async db =>
        {
            await Notifier.PublishAsync(db, new NotificationDraft("sharing.invited", "Dacha"), [new(userId)], DateTimeOffset.UtcNow, Ct);
            await SendAsync(db);
        });

        var mail = Assert.Single(email.Sent);
        Assert.Equal("Dacha", mail.Subject);
        Assert.Contains("You were invited to a location in ModeSync", mail.Html, StringComparison.Ordinal);
        Assert.Contains("lang=\"en\"", mail.Html, StringComparison.Ordinal);
    }

    private Task SendAsync(ModeSyncDbContext db) =>
        DeliverySender.RunAsync(db, push, email, api.Services.GetRequiredService<IConnectionMultiplexer>(), DateTimeOffset.UtcNow.AddSeconds(1), Ct);

    private async Task<T> WithDbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    private Task WithDbAsync(Func<ModeSyncDbContext, Task> action) => WithDbAsync(async db => { await action(db); return 0; });

    public void Dispose() => api.Dispose();

    private sealed class FakePush : IPushSender
    {
        public ConcurrentBag<string> Sent { get; } = [];

        public HashSet<string> Invalid { get; } = [];

        public Task<(PushResult Result, string? Error)> SendAsync(PushMessage message, CancellationToken ct)
        {
            if (Invalid.Contains(message.Token))
            {
                return Task.FromResult<(PushResult, string?)>((PushResult.InvalidToken, "fcm 404"));
            }

            Sent.Add($"{message.Token}: {message.Title}");
            return Task.FromResult<(PushResult, string?)>((PushResult.Sent, null));
        }
    }

    private sealed class FakeEmail : IEmailSender
    {
        public ConcurrentBag<EmailMessage> Sent { get; } = [];

        public bool Configured => true;

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
