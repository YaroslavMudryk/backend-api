using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class SessionsTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "sessions");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_in_from_phone_app_and_browser_creates_two_sessions_with_their_devices()
    {
        var (subject, email) = NewAccount();
        await SignInFromPhoneAsync(subject, email);
        var browser = api.CreateClient().As(await SignInFromBrowserAsync(subject, email));

        var sessions = await List(browser);

        Assert.Equal(2, sessions.Count);
        var current = sessions[0];
        Assert.True(current.GetProperty("current").GetBoolean());
        Assert.True(current.GetProperty("online").GetBoolean());
        Assert.Equal("Desktop", current.GetProperty("name").GetString());
        Assert.Equal("WEB", current.GetProperty("client").GetString());
        Assert.Equal("Windows", current.GetProperty("os_name").GetString());
        Assert.Equal("11", current.GetProperty("os_version").GetString());

        var other = sessions[1];
        Assert.False(other.GetProperty("current").GetBoolean());
        Assert.Equal("Samsung Galaxy S26 Ultra", other.GetProperty("name").GetString());
        Assert.Equal("ANDROID", other.GetProperty("client").GetString());
        Assert.Equal("PHONE", other.GetProperty("device_kind").GetString());
        Assert.Equal("16", other.GetProperty("os_version").GetString());
    }

    [Fact]
    public async Task Custom_name_up_to_40_chars_replaces_the_device_name_and_empty_restores_it()
    {
        var (subject, email) = NewAccount();
        var client = api.CreateClient().As(await SignInFromBrowserAsync(subject, email));
        var id = (await List(client))[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Rename(client, id, new string('x', 41))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Rename(client, id, "  Робочий ПК ")).StatusCode);
        Assert.Equal("Робочий ПК", (await List(client))[0].GetProperty("name").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await Rename(client, id, "")).StatusCode);
        var restored = (await List(client))[0];
        Assert.Equal("Desktop", restored.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, restored.GetProperty("custom_name").ValueKind);
    }

    [Fact]
    public async Task Revoked_session_gets_401_at_once_and_its_refresh_token_stops_working()
    {
        var (subject, email) = NewAccount();
        var phone = await SignInFromPhoneAsync(subject, email);
        var browser = api.CreateClient().As(await SignInFromBrowserAsync(subject, email));
        var phoneSessionId = (await List(browser)).Single(s => !s.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid();
        var phoneClient = api.CreateClient().As(phone);
        Assert.Equal(HttpStatusCode.OK, (await phoneClient.GetAsync("/me/sessions", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await browser.DeleteAsync($"/me/sessions/{phoneSessionId}", Ct)).StatusCode);

        // Access-токен ще не сплив, але сесії вже немає.
        Assert.Equal(HttpStatusCode.Unauthorized, (await phoneClient.GetAsync("/me/sessions", Ct)).StatusCode);
        var refresh = await api.CreateClient().PostAsJsonAsync("/auth/refresh", new { refresh_token = phone.RefreshToken }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Single(await List(browser));
    }

    [Fact]
    public async Task Revoke_others_keeps_only_the_current_session()
    {
        var (subject, email) = NewAccount();
        var first = await SignInFromPhoneAsync(subject, email);
        await SignInFromPhoneAsync(subject, email);
        var current = api.CreateClient().As(await SignInFromBrowserAsync(subject, email));

        Assert.Equal(HttpStatusCode.NoContent, (await current.PostAsync("/me/sessions/revoke-others", null, Ct)).StatusCode);

        var left = Assert.Single(await List(current));
        Assert.True(left.GetProperty("current").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().As(first).GetAsync("/me/sessions", Ct)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        var userId = (await db.Users.SingleAsync(u => u.Email == email, Ct)).Id;
        var evt = await db.SecurityEvents.SingleAsync(e => e.UserId == userId && e.Type == SecurityEventType.AllSessionsRevoked, Ct);
        Assert.Equal(2, JsonElement.Parse(evt.Details!).GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Sessions_of_other_users_are_not_visible_or_revocable()
    {
        var (s1, e1) = NewAccount();
        var (s2, e2) = NewAccount();
        var mine = api.CreateClient().As(await SignInFromBrowserAsync(s1, e1));
        var theirs = api.CreateClient().As(await SignInFromBrowserAsync(s2, e2));
        var theirId = (await List(theirs))[0].GetProperty("id").GetGuid();

        Assert.Single(await List(mine));
        Assert.Equal(HttpStatusCode.NotFound, (await mine.DeleteAsync($"/me/sessions/{theirId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Rename(mine, theirId, "mine now")).StatusCode);
    }

    [Fact]
    public async Task Private_ip_gives_no_city_and_sign_in_still_works()
    {
        using var lan = new ApiFactory(containers, "sessions")
        {
            TestMiddleware = app => app.Use((HttpContext context, Func<Task> next) =>
            {
                context.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.168.1.10");
                return next();
            }),
        };
        var (subject, email) = NewAccount();
        var client = lan.CreateClient();
        var session = (await List(client.As(await FakeGoogle.SignInAsync(client, subject, email))))[0];

        Assert.Equal(JsonValueKind.Null, session.GetProperty("ip_city").ValueKind);
        Assert.Equal(JsonValueKind.Null, session.GetProperty("ip_country").ValueKind);
        await using var scope = lan.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().UserSessions.SingleAsync(s => s.Id == session.GetProperty("id").GetGuid(), Ct);
        Assert.Equal(System.Net.IPAddress.Parse("192.168.1.10"), stored.Ip);
    }

    private async Task<Tokens> SignInFromPhoneAsync(string subject, string email)
    {
        var response = await api.CreateClient().PostAsJsonAsync("/auth/google", new
        {
            id_token = FakeGoogle.IdToken(subject, email),
            device = new { client = "ANDROID", kind = "PHONE", brand = "Samsung", model = "Galaxy S26 Ultra", os_name = "Android", os_version = "16" },
        }, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Tokens>(Ct))!;
    }

    private async Task<Tokens> SignInFromBrowserAsync(string subject, string email)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("Sec-CH-UA-Platform", "\"Windows\"");
        client.DefaultRequestHeaders.Add("Sec-CH-UA-Platform-Version", "\"19.0.0\"");
        return await FakeGoogle.SignInAsync(client, subject, email);
    }

    private static async Task<List<JsonElement>> List(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/me/sessions", Ct)).EnumerateArray().ToList();

    private static Task<HttpResponseMessage> Rename(HttpClient client, Guid id, string name) =>
        client.PatchAsJsonAsync($"/me/sessions/{id}", new { custom_name = name }, Ct);

    private static (string Subject, string Email) NewAccount()
    {
        var subject = Guid.NewGuid().ToString("N");
        return (subject, $"{subject}@example.com");
    }

    public void Dispose() => api.Dispose();
}
