using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Stream;

/// <summary>Сценарій етапу 4: двоє в одній локації бачать дії одне одного наживо й у «Що нового».</summary>
public sealed class StageFourScenarioTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "stage4_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_members_see_tasks_comments_reactions_and_polls_live()
    {
        var home = await Household.CreateAsync(api);
        var (member, memberId) = await home.MemberAsync(LocationRole.Member);
        await using var ownerStream = await SseListener.OpenAsync(home.Owner);
        await using var memberStream = await SseListener.OpenAsync(member);

        // Власник додає справу — учасник бачить її без оновлення.
        var task = await IdAsync(await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Винести сміття" }, Ct));
        Assert.Equal(task, (await memberStream.NextAsync(e => e.Type == "task.created")).Data.GetProperty("entity_id").GetGuid());

        // Учасник коментує й дякує реакцією — власник бачить обидва.
        var comment = await IdAsync(await member.PostAsJsonAsync($"/tasks/{task}/comments", new { body = "Винесу ввечері" }, Ct));
        Assert.Equal(comment, (await ownerStream.NextAsync(e => e.Type == "comment.created")).Data.GetProperty("entity_id").GetGuid());
        await member.PostAsync($"/tasks/{task}/reactions/PRAY", null, Ct);
        Assert.Equal(memberId, (await ownerStream.NextAsync(e => e.Type == "task.reacted")).Data.GetProperty("user_id").GetGuid());

        // Голосування: учасник голосує — власник бачить подію й результат.
        var poll = await (await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/polls",
            new { question = "Коли їдемо на дачу?", options = (string[])["Субота", "Неділя"], results_visibility = "ALWAYS" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        await memberStream.NextAsync(e => e.Type == "poll.created");
        await member.PutAsJsonAsync($"/polls/{poll.GetProperty("id").GetGuid()}/vote", new { option_ids = new[] { poll.GetProperty("options")[1].GetProperty("id").GetGuid() } }, Ct);
        await ownerStream.NextAsync(e => e.Type == "poll.voted");

        // У «Що нового» власника — лише дії учасника, лічильник на картці збігається.
        var news = await home.Owner.GetFromJsonAsync<JsonElement>("/me/whats-new", Ct);
        Assert.All(news.GetProperty("items").EnumerateArray(), i => Assert.Equal(memberId, i.GetProperty("user_id").GetGuid()));
        Assert.Equal(["poll.voted", "task.reacted", "comment.created"], news.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("type").GetString()));
        var card = (await home.Owner.GetFromJsonAsync<JsonElement>("/home?mode=ALL", Ct)).GetProperty("locations")[0];
        Assert.Equal(3, card.GetProperty("whats_new").GetInt32());
    }

    public void Dispose() => api.Dispose();

    private static async Task<Guid> IdAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
}
