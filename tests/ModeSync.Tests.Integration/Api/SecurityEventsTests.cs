using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class SecurityEventsTests(Containers containers) : IDisposable
{
    private const string WindowsChrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private const string MacSafari = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15";

    private readonly ApiFactory api = new(containers, "security_events");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_in_from_a_new_device_is_marked_and_the_same_device_is_not()
    {
        var (subject, email) = NewAccount();
        await SignInAsync(subject, email, WindowsChrome);
        await SignInAsync(subject, email, WindowsChrome);
        var client = await SignInAsync(subject, email, MacSafari);

        var types = (await PageAsync(client)).Items.Select(e => e.GetProperty("type").GetString()).ToList();

        Assert.Equal(["SIGN_IN_NEW_DEVICE", "SIGN_IN", "SIGN_IN"], types);
        var newest = (await PageAsync(client)).Items[0];
        Assert.Equal("device", newest.GetProperty("details").GetProperty("new").GetString());
        Assert.Equal("macOS", newest.GetProperty("os_name").GetString());
        Assert.True(newest.GetProperty("current_session").GetBoolean());
    }

    [Fact]
    public async Task Admin_action_shows_as_admin_without_admin_id()
    {
        var (subject, email) = NewAccount();
        var client = await SignInAsync(subject, email, WindowsChrome);
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
            var user = await db.Users.SingleAsync(u => u.Email == email, Ct);
            db.SecurityEvents.Add(new SecurityEvent
            {
                UserId = user.Id,
                Type = SecurityEventType.SystemRoleChanged,
                Actor = SecurityActor.Admin,
                ActorId = Guid.NewGuid(),
                Reason = "support",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }

        var raw = await client.GetStringAsync("/me/security-events", Ct);
        var admin = JsonElement.Parse(raw).GetProperty("items")[0];

        Assert.Equal("ADMIN", admin.GetProperty("actor").GetString());
        Assert.False(admin.TryGetProperty("actor_id", out _));
        Assert.DoesNotContain("actor_id", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Events_are_paged_newest_first()
    {
        var (subject, email) = NewAccount();
        var client = await SignInAsync(subject, email, WindowsChrome);
        for (var i = 0; i < 4; i++)
        {
            await client.PostAsJsonAsync("/me/settings/reset", new { groups = (string[])["APPEARANCE"] }, Ct);
        }

        var first = await PageAsync(client, "?limit=3");
        var second = await PageAsync(client, $"?limit=3&cursor={first.NextCursor}");

        Assert.Equal(3, first.Items.Count);
        Assert.Equal(2, second.Items.Count);
        Assert.Null(second.NextCursor);
        Assert.Equal("SIGN_IN", second.Items[^1].GetProperty("type").GetString());
        var times = first.Items.Concat(second.Items).Select(e => e.GetProperty("created_at").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderDescending(), times);
    }

    private async Task<HttpClient> SignInAsync(string subject, string email, string userAgent)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("User-Agent", userAgent);
        return client.As(await FakeGoogle.SignInAsync(client, subject, email));
    }

    private static async Task<(List<JsonElement> Items, string? NextCursor)> PageAsync(HttpClient client, string query = "")
    {
        var page = await client.GetFromJsonAsync<JsonElement>("/me/security-events" + query, Ct);
        return (page.GetProperty("items").EnumerateArray().ToList(), page.GetProperty("next_cursor").GetString());
    }

    private static (string Subject, string Email) NewAccount()
    {
        var subject = Guid.NewGuid().ToString("N");
        return (subject, $"{subject}@example.com");
    }

    public void Dispose() => api.Dispose();
}
