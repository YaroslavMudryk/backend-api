using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Admin;

/// <summary>
/// Етап 7: адмін знаходить користувача, переглядає його застосунок лише для читання, блокує й розблоковує,
/// і кожна дія видна в журналі адміна.
/// </summary>
public sealed class StageSevenScenarioTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "stage7_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_finds_views_read_only_blocks_and_unblocks_a_user_and_every_step_is_in_the_journal()
    {
        var admin = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));
        var home = await Household.CreateAsync(api);
        await home.Owner.PatchAsJsonAsync("/me", new { display_name = "Оля Мудрик" }, Ct);
        await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Полити розсаду", zone_scope = "CUSTOM_PLACE", place_text = "Балкон" }, Ct);

        var found = (await admin.GetFromJsonAsync<JsonElement>("/admin/users?q=мудрик", Ct)).EnumerateArray().Single();
        var userId = found.GetProperty("id").GetGuid();
        Assert.Equal(home.OwnerId, userId);
        Assert.Equal("Квартира", (await admin.GetFromJsonAsync<JsonElement>($"/admin/users/{userId}", Ct)).GetProperty("locations")[0].GetProperty("name").GetString());

        var started = await (await admin.PostAsJsonAsync($"/admin/users/{userId}/impersonate", new { reason = "Скарга: не бачить справ", minutes = 15 }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var view = api.CreateClient();
        view.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", started.GetProperty("access_token").GetString());
        var tasks = await view.GetFromJsonAsync<JsonElement>($"/tasks?location_id={home.Location}", Ct);
        Assert.Equal("Полити розсаду", tasks[0].GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await view.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Хак" }, Ct)).StatusCode);
        await admin.PostAsync($"/admin/impersonations/{started.GetProperty("id")}/end", null, Ct);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/admin/users/{userId}/block", new { reason = "Спам в оголошеннях" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await home.Owner.GetAsync("/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/admin/users/{userId}/unblock", new { reason = "Пояснив, більше не повториться" }, Ct)).StatusCode);

        var journal = (await admin.GetFromJsonAsync<JsonElement>($"/admin/audit-log?user_id={userId}", Ct)).GetProperty("items").EnumerateArray()
            .Select(e => (e.GetProperty("action").GetString(), e.GetProperty("reason").GetString())).Reverse().ToList();
        Assert.Equal(
            [
                ("user.impersonation.start", "Скарга: не бачить справ"),
                ("user.impersonation.end", "Скарга: не бачить справ"),
                ("user.block", "Спам в оголошеннях"),
                ("user.unblock", "Пояснив, більше не повториться"),
            ],
            journal);
    }

    public void Dispose() => api.Dispose();
}
