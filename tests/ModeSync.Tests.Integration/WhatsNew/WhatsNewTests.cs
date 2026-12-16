using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.WhatsNew;

public sealed class WhatsNewTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "news_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Feed_has_only_others_events_from_the_last_two_days()
    {
        var home = await Household.CreateAsync(api);
        var (member, memberId) = await home.MemberAsync(LocationRole.Editor);
        await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Моє оголошення" }, Ct);
        var old = await TaskAsync(member, home.Location, "Стара справа");
        var fresh = await TaskAsync(member, home.Location, "Нова справа");
        await home.DbAsync(db => db.EntityChanges.Where(c => c.EntityId == old).ExecuteUpdateAsync(s => s.SetProperty(c => c.CreatedAt, DateTimeOffset.UtcNow.AddDays(-3)), Ct));

        var news = await home.Owner.GetFromJsonAsync<JsonElement>("/me/whats-new", Ct);

        var items = news.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([fresh], items.Select(i => i.GetProperty("entity_id").GetGuid()));
        Assert.Equal(("task.created", memberId, true), (items[0].GetProperty("type").GetString(), items[0].GetProperty("user_id").GetGuid(), items[0].GetProperty("unseen").GetBoolean()));
        Assert.DoesNotContain((await member.GetFromJsonAsync<JsonElement>("/me/whats-new", Ct)).GetProperty("items").EnumerateArray(),
            i => i.GetProperty("entity_type").GetString() == "task");
    }

    [Fact]
    public async Task Location_counter_matches_unseen_events_and_seen_resets_it_everywhere()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Editor);
        await TaskAsync(member, home.Location, "Винести сміття");
        await TaskAsync(member, home.Location, "Полити квіти");
        var secondDevice = api.CreateClient();
        secondDevice.DefaultRequestHeaders.Authorization = home.Owner.DefaultRequestHeaders.Authorization;

        Assert.Equal(2, await ChipAsync(home.Owner, home.Location));
        Assert.Equal(2, (await secondDevice.GetFromJsonAsync<JsonElement>("/me/whats-new", Ct)).GetProperty("total_unseen").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await home.Owner.PostAsJsonAsync("/me/whats-new/seen", new { location_id = home.Location }, Ct)).StatusCode);
        Assert.Equal(0, await ChipAsync(secondDevice, home.Location));

        await TaskAsync(member, home.Location, "Купити хліб");
        Assert.Equal(1, await ChipAsync(secondDevice, home.Location));
        Assert.Equal(3, (await home.Owner.GetFromJsonAsync<JsonElement>("/me/whats-new", Ct)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Private_task_of_another_member_is_not_in_the_feed()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        await member.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Подарунок", visibility = "PRIVATE" }, Ct);

        Assert.Equal(0, (await home.Owner.GetFromJsonAsync<JsonElement>("/me/whats-new", Ct)).GetProperty("total_unseen").GetInt32());
    }

    public void Dispose() => api.Dispose();

    private static async Task<Guid> TaskAsync(HttpClient client, Guid location, string title)
    {
        var response = await client.PostAsJsonAsync("/tasks", new { location_id = location, title }, Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<int> ChipAsync(HttpClient client, Guid location) =>
        (await client.GetFromJsonAsync<JsonElement>("/home?mode=ALL", Ct)).GetProperty("locations").EnumerateArray()
            .Single(l => l.GetProperty("id").GetGuid() == location).GetProperty("whats_new").GetInt32();
}
