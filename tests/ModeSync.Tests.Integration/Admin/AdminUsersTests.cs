using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Admin;

public sealed class AdminUsersTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "admin_users_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_finds_a_user_by_part_of_the_name_or_email()
    {
        var admin = await SignInAsync("boot", AdminEmail);
        var olena = await SignInAsync("olena", "olena.koval@example.com");
        await olena.PatchAsJsonAsync("/me", new { display_name = "Олена Коваль" }, Ct);
        await SignInAsync("petro", "petro@example.com");

        Assert.Equal(["olena.koval@example.com"], await FindAsync(admin, "Ковал"));
        Assert.Equal(["olena.koval@example.com"], await FindAsync(admin, "KOVAL@"));
        Assert.Equal(["petro@example.com"], await FindAsync(admin, "petr"));
    }

    [Fact]
    public async Task Card_shows_locations_sessions_and_identities_but_never_tokens_or_secrets()
    {
        var admin = await SignInAsync("boot", AdminEmail);
        var user = await SignInAsync("card", "card@example.com");
        var id = (await user.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("id").GetGuid();
        await user.PostAsJsonAsync("/locations", new { name = "Квартира", template = "EMPTY" }, Ct);
        await user.PutAsJsonAsync("/me/sessions/current/push-token", new { platform = "ANDROID", token = "secret-push-token-123" }, Ct);
        await admin.PostAsJsonAsync($"/admin/users/{id}/recovery-links", new { reason = "Втратив доступ" }, Ct);

        var raw = await admin.GetStringAsync($"/admin/users/{id}", Ct);
        var card = JsonElement.Parse(raw);

        Assert.Equal(("Квартира", "OWNER"), (card.GetProperty("locations")[0].GetProperty("name").GetString(), card.GetProperty("locations")[0].GetProperty("role").GetString()));
        Assert.True(card.GetProperty("sessions")[0].GetProperty("has_push_token").GetBoolean());
        Assert.Equal("GOOGLE", card.GetProperty("identities")[0].GetProperty("provider").GetString());
        Assert.Single(card.GetProperty("recovery_links").EnumerateArray());
        foreach (var secret in (string[])["secret-push-token-123", "token", "subject", "hash", "refresh"])
        {
            Assert.DoesNotContain(secret, raw.Replace("has_push_token", "", StringComparison.Ordinal).Replace("push_token", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        }

        var events = await admin.GetFromJsonAsync<JsonElement>($"/admin/users/{id}/security-events", Ct);
        Assert.Contains(events.GetProperty("items").EnumerateArray(), e => e.GetProperty("type").GetString() == "RECOVERY_LINK_CREATED");
    }

    private static async Task<List<string?>> FindAsync(HttpClient admin, string q) =>
        [.. (await admin.GetFromJsonAsync<JsonElement>($"/admin/users?q={Uri.EscapeDataString(q)}", Ct)).EnumerateArray().Select(u => u.GetProperty("email").GetString())];

    private async Task<HttpClient> SignInAsync(string subject, string email) =>
        api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, email));

    public void Dispose() => api.Dispose();
}
