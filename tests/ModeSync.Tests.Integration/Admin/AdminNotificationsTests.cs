using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Tests.Integration.Api;
using ModeSync.Tests.Integration.Stream;

namespace ModeSync.Tests.Integration.Admin;

public sealed class AdminNotificationsTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";
    private const string Type = "task.assigned";

    private readonly ApiFactory api = new(containers, "admin_notif_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task User_sees_a_locked_setting_marked_as_set_by_admin_but_cannot_change_it()
    {
        var admin = await AdminAsync();
        var (user, userId) = await Household.UserAsync(api, "locked");

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PutAsJsonAsync($"/admin/users/{userId}/notification-preferences", new { type_key = Type, channels = (string[])["IN_APP"], locked = true }, Ct)).StatusCode);
        (await admin.PutAsJsonAsync($"/admin/users/{userId}/notification-preferences",
            new { type_key = Type, channels = (string[])["IN_APP"], locked = true, reason = "Скарга на нічні push" }, Ct)).EnsureSuccessStatusCode();

        var state = TypeState(await user.GetFromJsonAsync<JsonElement>("/me/notification-settings", Ct));
        Assert.True(state.GetProperty("locked").GetBoolean());
        Assert.True(state.GetProperty("set_by_admin").GetBoolean());
        Assert.Equal(["IN_APP"], state.GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        var change = await user.PutAsJsonAsync("/me/notification-preferences", new { type_key = Type, channels = (string[])["PUSH", "IN_APP"] }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode);
    }

    [Fact]
    public async Task Audit_log_filters_by_admin_user_and_action_and_every_change_has_its_reason()
    {
        var admin = await AdminAsync();
        var adminId = (await admin.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("id").GetGuid();
        var (_, olena) = await Household.UserAsync(api, "olena");
        var (_, petro) = await Household.UserAsync(api, "petro");
        foreach (var user in (Guid[])[olena, petro])
        {
            await admin.PutAsJsonAsync($"/admin/users/{user}/notification-preferences", new { type_key = Type, channels = (string[])["EMAIL"], locked = false, reason = "Прохання користувача" }, Ct);
        }

        await admin.PatchAsJsonAsync("/admin/notification-settings", new { max_push_per_user_per_hour = 20, reason = "Забагато push уночі" }, Ct);
        await admin.PutAsJsonAsync($"/admin/notification-templates/{Type}/PUSH/uk", new { title_template = "📌 {title}", reason = "Іконка в push" }, Ct);

        var forOlena = await admin.GetFromJsonAsync<JsonElement>($"/admin/audit-log?admin_id={adminId}&user_id={olena}", Ct);
        var entry = Assert.Single(forOlena.GetProperty("items").EnumerateArray());
        Assert.Equal(("user.notification_preference.update", "Прохання користувача"), (entry.GetProperty("action").GetString(), entry.GetProperty("reason").GetString()));
        var settings = await admin.GetFromJsonAsync<JsonElement>("/admin/audit-log?action=notification_*", Ct);
        Assert.Equal(["notification_template.update", "notification_settings.update"], settings.GetProperty("items").EnumerateArray().Select(e => e.GetProperty("action").GetString()));
        Assert.All(settings.GetProperty("items").EnumerateArray(), e => Assert.False(string.IsNullOrEmpty(e.GetProperty("reason").GetString())));
        Assert.Empty((await admin.GetFromJsonAsync<JsonElement>($"/admin/audit-log?admin_id={olena}", Ct)).GetProperty("items").EnumerateArray());

        var preview = await (await admin.PostAsJsonAsync("/admin/notification-templates/preview", new { title_template = "📌 {title}", title = "Полити розсаду" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("📌 Полити розсаду", preview.GetProperty("title").GetString());
    }

    [Fact]
    public async Task New_banner_reaches_connected_clients_without_a_restart()
    {
        var admin = await AdminAsync();
        var (user, _) = await Household.UserAsync(api, "banner");
        await using var stream = await SseListener.OpenAsync(user);

        var created = await (await admin.PostAsJsonAsync("/admin/banners", new
        {
            level = "WARNING", text_uk = "Технічні роботи о 23:00", text_en = "Maintenance at 23:00", ends_at = DateTimeOffset.UtcNow.AddHours(2), reason = "Оновлення БД",
        }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        var seen = await stream.NextAsync(e => e.Type == "banners");
        Assert.Equal(created.GetProperty("id").GetGuid(), seen.Data.GetProperty("id").GetGuid());
        Assert.Contains((await user.GetFromJsonAsync<JsonElement>("/me/banners", Ct)).EnumerateArray(), b => b.GetProperty("text").GetString() == "Технічні роботи о 23:00");
    }

    private static JsonElement TypeState(JsonElement settings) =>
        settings.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("types").EnumerateArray()).Single(t => t.GetProperty("key").GetString() == Type);

    private async Task<HttpClient> AdminAsync() => api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));

    public void Dispose() => api.Dispose();
}
