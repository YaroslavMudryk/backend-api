using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Infrastructure.Reminders;
using ModeSync.Tests.Integration.Api;
using StackExchange.Redis;

namespace ModeSync.Tests.Integration.Notifications;

/// <summary>Критерій етапу 6: нагадування о 07:00 — push і лист лише тим, кому дозволено; тихі години не будять, крім тривоги.</summary>
public sealed class StageSixScenarioTests : IDisposable
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private readonly Push push = new();
    private readonly Email email = new();
    private readonly ApiFactory api;

    public StageSixScenarioTests(Containers containers)
    {
        // Фонова DeliverySendJob у тестовому API надсилає тими самими фейками, тож гонка з нею не губить доставок.
        api = new(containers, "stage6_" + Guid.NewGuid().ToString("N")[..10])
        {
            TestServices = s => s.AddSingleton<IPushSender>(push).AddSingleton<IEmailSender>(email),
        };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seven_am_reminder_reaches_only_allowed_channels_and_quiet_hours_hold_everything_but_the_alert()
    {
        var tomorrow = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Kyiv).Date).AddDays(1);
        var night = LocalTime.ToUtc(tomorrow, new TimeOnly(3, 0), Kyiv);
        var morning = LocalTime.ToUtc(tomorrow, new TimeOnly(7, 0), Kyiv);

        var (anna, annaId) = await UserAsync("anna", "anna-phone", ["PUSH", "IN_APP", "EMAIL"]);
        var (bohdan, _) = await UserAsync("bohdan", "bohdan-phone", ["IN_APP"]);
        await anna.PostAsJsonAsync("/reminders", new { title = "Таблетки", remind_at = morning }, Ct);
        await anna.PostAsJsonAsync("/reminders", new { title = "Полити розсаду", remind_at = night }, Ct);
        await bohdan.PostAsJsonAsync("/reminders", new { title = "Вигуляти пса", remind_at = morning }, Ct);

        // 03:00 — тихі години: нагадування чекає ранку, тривога будить.
        await RunAsync(night, db => Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.AlertStarted, "Повітряна тривога"), [new(annaId)], night, Ct));
        Assert.Equal(["anna-phone: Повітряна тривога"], push.Sent);
        Assert.Empty(email.Sent);

        // 07:00 — тихі години скінчилися.
        await RunAsync(morning);
        Assert.Equal(["anna-phone: Повітряна тривога", "anna-phone: Полити розсаду", "anna-phone: Таблетки"], push.Sent.Order());
        Assert.Equal([("anna@example.com", "Полити розсаду"), ("anna@example.com", "Таблетки")], email.Sent.Select(m => (m.To, m.Subject)).Order());

        // Богдан дозволив нагадуванням лише центр сповіщень: ні push, ні листа, але в центрі воно є.
        Assert.DoesNotContain(push.Sent, p => p.StartsWith("bohdan", StringComparison.Ordinal));
        Assert.DoesNotContain(email.Sent, m => m.To.StartsWith("bohdan", StringComparison.Ordinal));
        Assert.Equal(1, (await bohdan.GetFromJsonAsync<System.Text.Json.JsonElement>("/notifications", Ct)).GetArrayLength());
    }

    private async Task<(HttpClient Client, Guid Id)> UserAsync(string name, string token, string[] channels)
    {
        var client = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), name, $"{name}@example.com"));
        var id = (await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/me", Ct)).GetProperty("id").GetGuid();
        (await client.PatchAsJsonAsync("/me", new { timezone = "Europe/Kyiv" }, Ct)).EnsureSuccessStatusCode();
        (await client.PatchAsJsonAsync("/me/notification-settings", new { quiet_hours_start = "23:00", quiet_hours_end = "07:00" }, Ct)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("/me/notification-preferences", new { type_key = "reminder.custom", channels }, Ct)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("/me/sessions/current/push-token", new { platform = "ANDROID", token }, Ct)).EnsureSuccessStatusCode();
        return (client, id);
    }

    /// <summary>Як фонові задачі в цей момент: нагадування → дайджест / кінець тихих годин → доставка.</summary>
    private async Task RunAsync(DateTimeOffset now, Func<ModeSyncDbContext, Task>? also = null)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        await ReminderDispatcher.DispatchAsync(db, now, Ct);
        if (also is not null)
        {
            await also(db);
        }

        await NotificationDigest.RunAsync(db, now, Ct);
        await DeliverySender.RunAsync(db, push, email, api.Services.GetRequiredService<IConnectionMultiplexer>(), now, Ct);
    }

    public void Dispose() => api.Dispose();

    private sealed class Push : IPushSender
    {
        public ConcurrentQueue<string> Sent { get; } = new();

        public Task<(PushResult Result, string? Error)> SendAsync(PushMessage message, CancellationToken ct)
        {
            Sent.Enqueue($"{message.Token}: {message.Title}");
            return Task.FromResult<(PushResult, string?)>((PushResult.Sent, null));
        }
    }

    private sealed class Email : IEmailSender
    {
        public ConcurrentQueue<EmailMessage> Sent { get; } = new();

        public bool Configured => true;

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            Sent.Enqueue(message);
            return Task.CompletedTask;
        }
    }
}
