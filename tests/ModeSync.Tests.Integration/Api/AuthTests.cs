using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class AuthTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "auth");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_sign_in_creates_the_user_and_the_next_finds_it()
    {
        var subject = Unique();
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("Accept-Language", "en-US");

        var first = await FakeGoogle.SignInAsync(client, subject, $"{subject}@Example.com");
        var second = await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com");

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        var user = await db.Users.Include(u => u.Identities).SingleAsync(u => u.Email == $"{subject}@example.com", Ct);
        Assert.Equal("en", user.Language);
        Assert.Equal(SystemRole.User, user.SystemRole);
        Assert.Equal(IdentityProvider.Google, Assert.Single(user.Identities).Provider);
        Assert.Equal(2, await db.UserSessions.CountAsync(s => s.UserId == user.Id, Ct));
        Assert.Equal(2, await db.SecurityEvents.CountAsync(e => e.UserId == user.Id && e.Type == SecurityEventType.SignIn, Ct));
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
    }

    [Fact]
    public async Task Access_token_lives_15_minutes_and_refresh_token_60_days()
    {
        var subject = Unique();
        var tokens = await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com");

        var jwt = new JsonWebToken(tokens.AccessToken);
        Assert.Equal(TimeSpan.FromMinutes(15), jwt.ValidTo - jwt.IssuedAt);
        Assert.Equal(900, tokens.ExpiresIn);
        Assert.Equal("USER", jwt.GetClaim("system_role").Value);
        Assert.True(Guid.TryParse(jwt.GetClaim("session_id").Value, out _));

        await using var scope = api.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().RefreshTokens
            .SingleAsync(t => t.Session.UserId == Guid.Parse(jwt.Subject), Ct);
        Assert.Equal(TimeSpan.FromDays(60), stored.ExpiresAt - stored.CreatedAt);
        // Сирий токен ніде не зберігається: лише SHA-256.
        Assert.NotEqual(tokens.RefreshToken, stored.TokenHash);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tokens.RefreshToken))), stored.TokenHash);
    }

    public static TheoryData<string, string> BadGoogleTokens => new()
    {
        { "foreign audience", FakeGoogle.IdToken("s1", "a@example.com", audience: "someone-else.apps.googleusercontent.com") },
        { "expired", FakeGoogle.IdToken("s1", "a@example.com", expires: DateTime.UtcNow.AddMinutes(-5)) },
        { "foreign issuer", FakeGoogle.IdToken("s1", "a@example.com", issuer: "https://evil.example.com") },
        { "email not verified", FakeGoogle.IdToken("s1", "a@example.com", emailVerified: false) },
        { "not signed by Google", FakeGoogle.IdToken("s1", "a@example.com", key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" }) },
        { "garbage", "not-a-token" },
    };

    [Theory]
    [MemberData(nameof(BadGoogleTokens))]
    public async Task Invalid_google_token_is_rejected(string reason, string idToken)
    {
        var response = await api.CreateClient().PostAsJsonAsync("/auth/google", new { id_token = idToken }, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, reason);
        Assert.Equal("invalid_google_token", await ErrorCode(response));
    }

    [Fact]
    public async Task Refresh_rotates_the_token_and_reuse_revokes_the_whole_session()
    {
        var subject = Unique();
        var client = api.CreateClient();
        var original = await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com");

        var rotated = await Refresh(client, original.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        var next = (await rotated.Content.ReadFromJsonAsync<Tokens>(Ct))!;
        Assert.NotEqual(original.RefreshToken, next.RefreshToken);

        var reuse = await Refresh(client, original.RefreshToken);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        Assert.Equal("invalid_refresh_token", await ErrorCode(reuse));
        // Сесію відкликано: навіть новий токен більше не діє.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(client, next.RefreshToken)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        var sessionId = Guid.Parse(new JsonWebToken(original.AccessToken).GetClaim("session_id").Value);
        Assert.NotNull((await db.UserSessions.SingleAsync(s => s.Id == sessionId, Ct)).RevokedAt);
        var revoked = await db.SecurityEvents.SingleAsync(e => e.SessionId == sessionId && e.Type == SecurityEventType.SessionRevoked, Ct);
        Assert.Equal(SecurityActor.System, revoked.Actor);
        Assert.Equal("refresh_token_reuse", JsonElement.Parse(revoked.Details!).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Logout_revokes_the_session()
    {
        var subject = Unique();
        var client = api.CreateClient();
        var tokens = await FakeGoogle.SignInAsync(client, subject, $"{subject}@example.com");

        Assert.Equal(HttpStatusCode.NoContent, (await client.As(tokens).PostAsync("/auth/logout", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Refresh(api.CreateClient(), tokens.RefreshToken)).StatusCode);
    }

    [Fact]
    public async Task Last_identity_cannot_be_removed()
    {
        var subject = Unique();
        var email = $"{subject}@example.com";
        var client = api.CreateClient();
        var tokens = await FakeGoogle.SignInAsync(client, subject, email);
        // Другий Google-акаунт з тим самим підтвердженим email прив'язується до того ж користувача.
        await FakeGoogle.SignInAsync(api.CreateClient(), subject + "-second", email);
        client.As(tokens);

        var identities = (await client.GetFromJsonAsync<JsonElement>("/me/identities", Ct)).EnumerateArray().ToList();
        Assert.Equal(2, identities.Count);
        Assert.All(identities, i => Assert.Equal("GOOGLE", i.GetProperty("provider").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/me/identities/{identities[0].GetProperty("id")}", Ct)).StatusCode);
        var last = await client.DeleteAsync($"/me/identities/{identities[1].GetProperty("id")}", Ct);

        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        Assert.Equal("last_identity", await ErrorCode(last));
    }

    [Fact]
    public async Task Endpoints_require_a_valid_access_token()
    {
        var response = await api.CreateClient().GetAsync("/me/identities", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", await ErrorCode(response));
    }

    private static Task<HttpResponseMessage> Refresh(HttpClient client, string refreshToken) =>
        client.PostAsJsonAsync("/auth/refresh", new { refresh_token = refreshToken }, Ct);

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString();

    private static string Unique() => Guid.NewGuid().ToString("N");

    [Fact]
    public async Task Dev_sign_in_page_carries_the_google_client_id()
    {
        var response = await api.CreateClient().GetAsync("/dev/sign-in", TestContext.Current.CancellationToken);
        var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"data-client_id=\"{FakeGoogle.ClientId}\"", html, StringComparison.Ordinal);
    }

    public void Dispose() => api.Dispose();
}
