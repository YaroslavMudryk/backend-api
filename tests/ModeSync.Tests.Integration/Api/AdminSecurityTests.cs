using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class AdminSecurityTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "admin_sec_" + Guid.NewGuid().ToString("N")[..12])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Block_ends_all_sessions_and_sign_in_shows_reason_and_date()
    {
        var admin = await AdminAsync();
        var phone = await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com");
        var laptop = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com"));
        var id = await UserIdAsync("u1@example.com");
        var until = DateTimeOffset.UtcNow.AddDays(3);

        var block = await admin.PostAsJsonAsync($"/admin/users/{id}/block", new { reason = "Спам", until }, Ct);

        Assert.Equal(HttpStatusCode.OK, block.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.GetAsync("/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().As(phone).GetAsync("/me", Ct)).StatusCode);

        var signIn = await api.CreateClient().PostAsJsonAsync("/auth/google", new { id_token = FakeGoogle.IdToken("u1", "u1@example.com") }, Ct);
        var problem = await signIn.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(HttpStatusCode.Forbidden, signIn.StatusCode);
        Assert.Equal("account_blocked", problem.GetProperty("error_code").GetString());
        Assert.Equal("Спам", problem.GetProperty("reason").GetString());
        Assert.Equal(until.ToUnixTimeSeconds(), problem.GetProperty("blocked_until").GetDateTimeOffset().ToUnixTimeSeconds());

        var refresh = await api.CreateClient().PostAsJsonAsync("/auth/refresh", new { refresh_token = phone.RefreshToken }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refresh.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/admin/users/{id}/unblock", new { reason = "Помилка" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().PostAsJsonAsync("/auth/google", new { id_token = FakeGoogle.IdToken("u1", "u1@example.com") }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Expired_block_no_longer_applies()
    {
        var admin = await AdminAsync();
        await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com");
        var id = await UserIdAsync("u1@example.com");
        await admin.PostAsJsonAsync($"/admin/users/{id}/block", new { reason = "Пауза", until = DateTimeOffset.UtcNow.AddHours(1) }, Ct);
        await DbAsync(db => db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.BlockedUntil, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));

        var signIn = await api.CreateClient().PostAsJsonAsync("/auth/google", new { id_token = FakeGoogle.IdToken("u1", "u1@example.com") }, Ct);

        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
    }

    [Fact]
    public async Task Admin_cannot_block_self_and_needs_a_reason_and_a_future_date()
    {
        var admin = await AdminAsync();
        var adminId = await UserIdAsync(AdminEmail);

        var self = await admin.PostAsJsonAsync($"/admin/users/{adminId}/block", new { reason = "test" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("cannot_block_self", (await self.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());

        await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com");
        var id = await UserIdAsync("u1@example.com");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync($"/admin/users/{id}/block", new { reason = " " }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync($"/admin/users/{id}/block", new { reason = "x", until = DateTimeOffset.UtcNow.AddDays(-1) }, Ct)).StatusCode);

        // Іншого адміна заблокувати можна; його сесії одразу закінчуються.
        await admin.PatchAsJsonAsync($"/admin/users/{id}/system-role", new { role = "ADMIN", reason = "helper" }, Ct);
        var second = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com"));
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/admin/users/{id}/block", new { reason = "rotation" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/admin/users", Ct)).StatusCode);
    }

    [Fact]
    public async Task Recovery_link_works_once_links_the_new_account_and_ends_old_sessions()
    {
        var admin = await AdminAsync();
        var old = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "lost", "lost@example.com"));
        var id = await UserIdAsync("lost@example.com");
        var link = await (await admin.PostAsJsonAsync($"/admin/users/{id}/recovery-links", new { reason = "Втрачено Google" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var token = link.GetProperty("token").GetString();

        var recover = await api.CreateClient().PostAsJsonAsync("/auth/recover", new { token, id_token = FakeGoogle.IdToken("new", "new@example.com") }, Ct);
        Assert.Equal(HttpStatusCode.OK, recover.StatusCode);
        var tokens = (await recover.Content.ReadFromJsonAsync<Tokens>(Ct))!;

        Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/me", Ct)).StatusCode);
        var me = api.CreateClient().As(tokens);
        Assert.Equal("lost@example.com", (await me.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("email").GetString());
        Assert.Equal(2, (await me.GetFromJsonAsync<JsonElement>("/me/identities", Ct)).GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, (await api.CreateClient().PostAsJsonAsync("/auth/google", new { id_token = FakeGoogle.IdToken("new", "new@example.com") }, Ct)).StatusCode);

        var again = await api.CreateClient().PostAsJsonAsync("/auth/recover", new { token, id_token = FakeGoogle.IdToken("other", "other@example.com") }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal("recovery_link_invalid", (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());

        await DbAsync(async db =>
        {
            var link = await db.AccountRecoveryLinks.SingleAsync(l => l.UserId == id, Ct);
            Assert.NotEqual(token, link.TokenHash);
            Assert.Equal(64, link.TokenHash.Length);
            return 0;
        });
    }

    [Fact]
    public async Task Recovery_link_expires_after_24_hours()
    {
        var admin = await AdminAsync();
        await FakeGoogle.SignInAsync(api.CreateClient(), "lost", "lost@example.com");
        var id = await UserIdAsync("lost@example.com");
        var link = await (await admin.PostAsJsonAsync($"/admin/users/{id}/recovery-links", new { reason = "Втрачено Google" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.InRange(link.GetProperty("expires_at").GetDateTimeOffset() - DateTimeOffset.UtcNow, TimeSpan.FromHours(23.9), TimeSpan.FromHours(24));
        await DbAsync(db => db.AccountRecoveryLinks.ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, l => l.CreatedAt), Ct));

        var recover = await api.CreateClient().PostAsJsonAsync("/auth/recover",
            new { token = link.GetProperty("token").GetString(), id_token = FakeGoogle.IdToken("new", "new@example.com") }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, recover.StatusCode);
    }

    [Fact]
    public async Task Every_admin_action_writes_audit_and_a_user_security_event()
    {
        var admin = await AdminAsync();
        var user = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com"));
        await FakeGoogle.SignInAsync(api.CreateClient(), "u1b", "u1@example.com");
        var id = await UserIdAsync("u1@example.com");
        var identities = (await user.GetFromJsonAsync<JsonElement>("/me/identities", Ct)).EnumerateArray().ToList();
        var sessionId = await DbAsync(db => db.UserSessions.Where(s => s.UserId == id).Select(s => s.Id).FirstAsync(Ct));

        var calls = new (HttpRequestMessage Request, string Action, SecurityEventType Event)[]
        {
            (Json(HttpMethod.Delete, $"/admin/users/{id}/sessions/{sessionId}", new { reason = "r1" }), "user.session.revoke", SecurityEventType.SessionRevoked),
            (Json(HttpMethod.Post, $"/admin/users/{id}/sessions/revoke-all", new { reason = "r2" }), "user.sessions.revoke_all", SecurityEventType.AllSessionsRevoked),
            (Json(HttpMethod.Post, $"/admin/users/{id}/settings/reset", new { reason = "r3", groups = (string[])["ALL"] }), "user.settings.reset", SecurityEventType.SettingsReset),
            (Json(HttpMethod.Post, $"/admin/users/{id}/recovery-links", new { reason = "r4" }), "user.recovery_link.create", SecurityEventType.RecoveryLinkCreated),
            (Json(HttpMethod.Delete, $"/admin/users/{id}/identities/{identities[1].GetProperty("id").GetGuid()}", new { reason = "r5" }), "user.identity.unlink", SecurityEventType.IdentityUnlinked),
            (Json(HttpMethod.Post, $"/admin/users/{id}/block", new { reason = "r6" }), "user.block", SecurityEventType.AccountBlocked),
            (Json(HttpMethod.Post, $"/admin/users/{id}/unblock", new { reason = "r7" }), "user.unblock", SecurityEventType.AccountUnblocked),
        };

        foreach (var (request, action, type) in calls)
        {
            var response = await admin.SendAsync(request, Ct);
            Assert.True(response.IsSuccessStatusCode, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            await DbAsync(async db =>
            {
                Assert.Equal(1, await db.AdminAuditLogs.CountAsync(a => a.TargetUserId == id && a.Action == action, Ct));
                var evt = await db.SecurityEvents.SingleAsync(e => e.UserId == id && e.Type == type && e.Actor == SecurityActor.Admin, Ct);
                Assert.NotNull(evt.Reason);
                return 0;
            });
        }
    }

    private async Task<HttpClient> AdminAsync() =>
        api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));

    private Task<Guid> UserIdAsync(string email) => DbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    private static HttpRequestMessage Json(HttpMethod method, string url, object body) => new(method, url) { Content = JsonContent.Create(body) };

    public void Dispose() => api.Dispose();
}
