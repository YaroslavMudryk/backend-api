using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class AdminRolesTests(Containers containers) : IDisposable
{
    private const string BootstrapEmail = "boot@example.com";

    // Своя БД на тест: перший адмін призначається, лише поки адмінів немає.
    private readonly ApiFactory api = new(containers, "admin_" + Guid.NewGuid().ToString("N")[..12])
    {
        Settings = { ["Bootstrap:AdminEmail"] = " Boot@Example.com " },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Bootstrap_email_becomes_the_first_admin_others_stay_users()
    {
        var admin = await FakeGoogle.SignInAsync(api.CreateClient(), "boot", BootstrapEmail);
        var user = await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com");

        Assert.Equal("ADMIN", new JsonWebToken(admin.AccessToken).GetClaim("system_role").Value);
        Assert.Equal("USER", new JsonWebToken(user.AccessToken).GetClaim("system_role").Value);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        var adminId = (await db.Users.SingleAsync(u => u.Email == BootstrapEmail, Ct)).Id;
        var change = await db.SecurityEvents.SingleAsync(e => e.UserId == adminId && e.Type == SecurityEventType.SystemRoleChanged, Ct);
        Assert.Equal(SecurityActor.System, change.Actor);
        Assert.Equal("ADMIN", JsonElement.Parse(change.Details!).GetProperty("to").GetString());
    }

    [Fact]
    public async Task Admin_endpoints_reject_users_and_anonymous()
    {
        await FakeGoogle.SignInAsync(api.CreateClient(), "boot", BootstrapEmail);
        var user = await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com");

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/admin/users", Ct)).StatusCode);
        var forbidden = await api.CreateClient().As(user).GetAsync("/admin/users", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal("forbidden", (await forbidden.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());
    }

    [Fact]
    public void Every_admin_endpoint_requires_the_admin_policy()
    {
        var endpoints = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/admin", StringComparison.Ordinal) == true)
            .ToList();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, e => Assert.Contains(e.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == "AdminOnly"));
    }

    [Fact]
    public async Task Roles_change_with_a_reason_and_the_last_admin_cannot_be_demoted()
    {
        var bootClient = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", BootstrapEmail));
        var otherTokens = await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "u1@example.com");
        var (bootId, otherId) = await Ids();

        var last = await SetRole(bootClient, bootId, "USER", "leaving");
        Assert.Equal(HttpStatusCode.Conflict, last.StatusCode);
        Assert.Equal("last_admin", await ErrorCode(last));

        var noReason = await SetRole(bootClient, otherId, "ADMIN", " ");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noReason.StatusCode);

        var promoted = await SetRole(bootClient, otherId, "ADMIN", "second admin");
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        Assert.Equal("ADMIN", (await promoted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("system_role").GetString());

        // Тепер адмінів двоє: перший може зняти роль із себе, і доступ зникає одразу, без нового токена.
        Assert.Equal(HttpStatusCode.OK, (await SetRole(bootClient, bootId, "USER", "handover")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bootClient.GetAsync("/admin/users", Ct)).StatusCode);
        var otherClient = api.CreateClient().As(otherTokens);
        Assert.Equal(HttpStatusCode.OK, (await otherClient.GetAsync("/admin/users?q=boot", Ct)).StatusCode);

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        var audit = await db.AdminAuditLogs.Where(a => a.Action == "user.system_role.update").OrderBy(a => a.CreatedAt).ToListAsync(Ct);
        Assert.Equal(2, audit.Count);
        Assert.Equal((bootId, otherId, "second admin"), (audit[0].AdminId, audit[0].TargetUserId!.Value, audit[0].Reason));
        Assert.Equal("USER", JsonElement.Parse(audit[0].Before!).GetProperty("system_role").GetString());
        Assert.Equal("ADMIN", JsonElement.Parse(audit[0].After!).GetProperty("system_role").GetString());
        Assert.Equal(2, await db.SecurityEvents.CountAsync(e => e.Type == SecurityEventType.SystemRoleChanged && e.Actor == SecurityActor.Admin, Ct));
    }

    [Fact]
    public async Task Admin_can_search_users_by_email_and_role()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", BootstrapEmail));
        await FakeGoogle.SignInAsync(api.CreateClient(), "u1", "olia@example.com");
        await FakeGoogle.SignInAsync(api.CreateClient(), "u2", "petro@example.com");

        var found = await admin.GetFromJsonAsync<JsonElement>("/admin/users?q=OLIA", Ct);
        var admins = await admin.GetFromJsonAsync<JsonElement>("/admin/users?system_role=ADMIN", Ct);

        Assert.Equal("olia@example.com", Assert.Single(found.EnumerateArray()).GetProperty("email").GetString());
        Assert.Equal(BootstrapEmail, Assert.Single(admins.EnumerateArray()).GetProperty("email").GetString());
    }

    private async Task<(Guid Boot, Guid Other)> Ids()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>().Users;
        return ((await users.SingleAsync(u => u.Email == BootstrapEmail, Ct)).Id, (await users.SingleAsync(u => u.Email == "u1@example.com", Ct)).Id);
    }

    private static Task<HttpResponseMessage> SetRole(HttpClient client, Guid userId, string role, string reason) =>
        client.PatchAsJsonAsync($"/admin/users/{userId}/system-role", new { role, reason }, Ct);

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString();

    public void Dispose() => api.Dispose();
}
