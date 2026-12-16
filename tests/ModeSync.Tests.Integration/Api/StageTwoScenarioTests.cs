using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ModeSync.Tests.Integration.Api;

/// <summary>Сценарій завершення етапу 2: «створив Квартиру → запросив Олю → призначив справу барабаном → Оля відмітила виконання».</summary>
public sealed class StageTwoScenarioTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "stage2");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_flat_invite_olya_assign_by_drum_and_olya_completes()
    {
        var me = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), Guid.NewGuid().ToString("N"), $"{Guid.NewGuid():N}@example.com"));
        var olyaEmail = $"olya-{Guid.NewGuid():N}@example.com";
        var olya = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), Guid.NewGuid().ToString("N"), olyaEmail));

        // 1. Квартира з шаблону.
        var flat = await ReadAsync(await me.PostAsJsonAsync("/locations", new { name = "Квартира", template = "APARTMENT", color = "#2563eb" }, Ct), HttpStatusCode.Created);
        var flatId = flat.GetProperty("id").GetGuid();
        var kitchen = flat.GetProperty("zones").EnumerateArray().Single(z => z.GetProperty("name").GetString() == "Кухня").GetProperty("id").GetGuid();

        // 2. Знайшов Олю за email і запросив, вона прийняла.
        var found = Assert.Single((await me.GetFromJsonAsync<JsonElement>($"/users/search?q={olyaEmail}&location_id={flatId}", Ct)).EnumerateArray());
        var olyaId = found.GetProperty("id").GetGuid();
        await ReadAsync(await me.PostAsJsonAsync($"/locations/{flatId}/invites", new { user_id = olyaId, role = "MEMBER" }, Ct), HttpStatusCode.Created);
        var invite = Assert.Single((await olya.GetFromJsonAsync<JsonElement>("/invites", Ct)).EnumerateArray());
        await ReadAsync(await olya.PostAsync($"/invites/{invite.GetProperty("id").GetGuid()}/accept", null, Ct), HttpStatusCode.OK);

        // 3. Справа на кухні, відповідальний — за «Циганським барабаном».
        var task = await ReadAsync(await me.PostAsJsonAsync("/tasks", new { location_id = flatId, title = "Помити посуд", zone_scope = "ZONES", zone_ids = (Guid[])[kitchen], due_preset = "TODAY" }, Ct), HttpStatusCode.Created);
        var taskId = task.GetProperty("id").GetGuid();
        var meId = task.GetProperty("created_by").GetGuid();
        await ReadAsync(await me.PatchAsJsonAsync($"/tasks/{taskId}/assign", new { assignee_mode = "USERS", user_ids = (Guid[])[meId, olyaId], assignee_order = "RANDOM" }, Ct), HttpStatusCode.OK);

        // Крутимо, доки не випаде Оля (той самий результат двічі поспіль не випадає, тож щонайбільше два крутіння).
        JsonElement spin;
        do
        {
            spin = await ReadAsync(await me.PostAsync($"/tasks/{taskId}/draw", null, Ct), HttpStatusCode.Created);
        }
        while (spin.GetProperty("result_user_id").GetGuid() != olyaId);

        await ReadAsync(await me.PostAsync($"/tasks/{taskId}/draw/{spin.GetProperty("id").GetGuid()}/confirm", null, Ct), HttpStatusCode.OK);

        // 4. Оля бачить справу в «сьогодні» на кухні серед своїх і відмічає виконання.
        var today = await olya.GetFromJsonAsync<JsonElement>($"/tasks/today?zone_id={kitchen}", Ct);
        Assert.Contains(today.EnumerateArray(), t => t.GetProperty("id").GetGuid() == taskId);
        Assert.Contains((await olya.GetFromJsonAsync<JsonElement>("/tasks?assigned_to=me", Ct)).EnumerateArray(), t => t.GetProperty("id").GetGuid() == taskId);
        var done = await ReadAsync(await olya.PatchAsync($"/tasks/{taskId}/complete", null, Ct), HttpStatusCode.OK);
        Assert.Equal("DONE", done.GetProperty("status").GetString());
        Assert.Equal(olyaId, done.GetProperty("completed_by").GetGuid());

        var history = await me.GetFromJsonAsync<JsonElement>($"/tasks/{taskId}/activity", Ct);
        Assert.Equal("COMPLETED", history[0].GetProperty("action").GetString());
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    public void Dispose() => api.Dispose();
}
