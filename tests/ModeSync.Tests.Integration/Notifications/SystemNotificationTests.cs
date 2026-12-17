using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Notifications;

public sealed class SystemNotificationTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";
    private const string WindowsChrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private const string MacSafari = "Mozilla/5.0 (Macintosh; Intel Mac OS X 15_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/19.0 Safari/605.1.15";

    private readonly ApiFactory api = new(containers, "sysnotify_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Banner_is_shown_to_its_audience_in_its_period_and_not_after_dismissal()
    {
        var admin = await AdminAsync();
        var web = await SignInAsync("banner", WindowsChrome);
        var now = DateTimeOffset.UtcNow;
        var all = await CreateAsync(admin, new { level = "WARNING", text_uk = "Технічні роботи", text_en = "Maintenance", audience = "ALL", ends_at = now.AddHours(2) });
        await CreateAsync(admin, new { level = "INFO", text_uk = "Для адмінів", text_en = "Admins", audience = "ADMINS", ends_at = now.AddHours(2) });
        await CreateAsync(admin, new { level = "INFO", text_uk = "Мобільний", text_en = "Mobile", audience = "MOBILE", ends_at = now.AddHours(2) });
        await CreateAsync(admin, new { level = "INFO", text_uk = "Завтра", text_en = "Tomorrow", audience = "ALL", starts_at = now.AddDays(1), ends_at = now.AddDays(2) });
        await CreateAsync(admin, new { level = "INFO", text_uk = "Обов'язковий", text_en = "Sticky", audience = "WEB", dismissible = false, ends_at = now.AddHours(2) });

        Assert.Equal(["Технічні роботи", "Обов'язковий"], await TextsAsync(web));
        Assert.Contains("Для адмінів", await TextsAsync(admin));

        Assert.Equal(HttpStatusCode.NoContent, (await web.PostAsync($"/me/banners/{all}/dismiss", null, Ct)).StatusCode);

        Assert.Equal(["Обов'язковий"], await TextsAsync(web));
        Assert.Contains("Технічні роботи", await TextsAsync(admin));
    }

    [Fact]
    public async Task Sign_in_from_a_new_device_notifies_with_device_and_sign_out_target_unless_turned_off()
    {
        var laptop = await SignInAsync("newdevice", WindowsChrome);
        await SignInAsync("newdevice", MacSafari);

        var only = Assert.Single((await laptop.GetFromJsonAsync<JsonElement>("/notifications", Ct)).EnumerateArray());
        Assert.Equal(("Вхід з нового пристрою", "session"), (only.GetProperty("title").GetString(), only.GetProperty("target_type").GetString()));
        Assert.StartsWith("Desktop (macOS). Якщо це не ви", only.GetProperty("body").GetString(), StringComparison.Ordinal);
        var sessions = await laptop.GetFromJsonAsync<JsonElement>("/me/sessions", Ct);
        Assert.Contains(sessions.EnumerateArray(), s => s.GetProperty("id").GetGuid() == only.GetProperty("target_id").GetGuid());

        await laptop.PatchAsJsonAsync("/me", new { notify_new_sign_in = false }, Ct);
        await SignInAsync("newdevice", "Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0");
        Assert.Equal(1, (await laptop.GetFromJsonAsync<JsonElement>("/notifications", Ct)).GetArrayLength());
    }

    [Fact]
    public async Task Block_sends_an_email_with_the_reason_and_date()
    {
        var admin = await AdminAsync();
        await SignInAsync("blocked", WindowsChrome);
        var id = await DbAsync(db => db.Users.Where(u => u.Email == "blocked@example.com").Select(u => u.Id).SingleAsync(Ct));
        var until = new DateTimeOffset(2030, 1, 15, 12, 0, 0, TimeSpan.Zero);

        (await admin.PostAsJsonAsync($"/admin/users/{id}/block", new { reason = "Спам", until }, Ct)).EnsureSuccessStatusCode();

        var email = await DbAsync(db => db.NotificationDeliveries.Where(d => d.UserId == id && d.Channel == NotificationChannels.Email)
            .Join(db.Notifications, d => d.NotificationId, n => n.Id, (d, n) => new { d.Status, n.Title, n.Body }).SingleAsync(Ct));
        Assert.NotEqual(DeliveryStatus.Deferred, email.Status);
        Assert.Equal(("Ваш акаунт заблоковано", "Причина: Спам. Блокування діє до 2030-01-15 12:00 UTC."), (email.Title, email.Body));
    }

    private static async Task<Guid> CreateAsync(HttpClient admin, object banner)
    {
        var response = await admin.PostAsJsonAsync("/admin/banners", banner, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<List<string?>> TextsAsync(HttpClient client) =>
        [.. (await client.GetFromJsonAsync<JsonElement>("/me/banners", Ct)).EnumerateArray().Select(b => b.GetProperty("text").GetString())];

    private async Task<HttpClient> SignInAsync(string subject, string userAgent)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("User-Agent", userAgent);
        return client.As(await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com"));
    }

    private async Task<HttpClient> AdminAsync() => await SignInAsync("boot", WindowsChrome);

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    public void Dispose() => api.Dispose();
}
