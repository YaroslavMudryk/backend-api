using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Announcements;

public sealed class AnnouncementsTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "ann_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Viewer_cannot_create_and_member_cannot_pin()
    {
        var home = await Household.CreateAsync(api);
        var (viewer, _) = await home.MemberAsync(LocationRole.Viewer, "viewer");
        var (member, _) = await home.MemberAsync(LocationRole.Member);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Привіт" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Важливо", is_pinned = true }, Ct)).StatusCode);
        var created = await member.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Сантехнік у суботу з 10 до 12" }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.DeleteAsync($"/announcements/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await home.Owner.PatchAsJsonAsync($"/announcements/{id}", new { body = "Чуже" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await home.Owner.PatchAsJsonAsync($"/announcements/{id}", new { is_pinned = true }, Ct)).StatusCode);
        Assert.Single((await viewer.GetFromJsonAsync<JsonElement>($"/locations/{home.Location}/announcements?pinned=true", Ct)).EnumerateArray());
    }

    [Fact]
    public async Task Read_is_recorded_once_and_author_sees_who_did_not_read()
    {
        var home = await Household.CreateAsync(api);
        var (member, memberId) = await home.MemberAsync(LocationRole.Member);
        var (_, viewerId) = await home.MemberAsync(LocationRole.Viewer, "viewer");
        var created = await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { title = "Домофон", body = "Новий код 4521" }, Ct);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var first = await (await member.PostAsync($"/announcements/{id}/read", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var readAt = await home.DbAsync(db => db.AnnouncementReads.Where(r => r.AnnouncementId == id).Select(r => r.ReadAt).SingleAsync(Ct));
        var second = await (await member.PostAsync($"/announcements/{id}/read", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal((1, 3, true), (first.GetProperty("read_count").GetInt32(), first.GetProperty("member_count").GetInt32(), first.GetProperty("read_by_me").GetBoolean()));
        Assert.Equal(1, second.GetProperty("read_count").GetInt32());
        Assert.Equal(readAt, await home.DbAsync(db => db.AnnouncementReads.Where(r => r.AnnouncementId == id).Select(r => r.ReadAt).SingleAsync(Ct)));

        var reads = await home.Owner.GetFromJsonAsync<JsonElement>($"/announcements/{id}/reads", Ct);
        Assert.Equal([memberId], reads.GetProperty("read").EnumerateArray().Select(r => r.GetProperty("user_id").GetGuid()));
        Assert.Equal([home.OwnerId, viewerId], reads.GetProperty("not_read").EnumerateArray().Select(r => r.GetProperty("user_id").GetGuid()));
    }

    [Fact]
    public async Task Poll_does_not_count_a_vote_twice_and_hides_anonymous_voters()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var (viewer, _) = await home.MemberAsync(LocationRole.Viewer, "viewer");
        var created = await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/polls",
            new { question = "Що готуємо в неділю?", options = (string[])["Борщ", "Вареники"], is_anonymous = true, results_visibility = "AFTER_VOTE" }, Ct);
        var poll = await created.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var id = poll.GetProperty("id").GetGuid();
        var (borsch, dumplings) = (poll.GetProperty("options")[0].GetProperty("id").GetGuid(), poll.GetProperty("options")[1].GetProperty("id").GetGuid());

        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync($"/polls/{id}/vote", new { option_ids = new[] { borsch } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await member.PutAsJsonAsync($"/polls/{id}/vote", new { option_ids = new[] { borsch, dumplings } }, Ct)).StatusCode);
        var hidden = await viewer.GetFromJsonAsync<JsonElement>($"/polls/{id}/results", Ct);
        Assert.False(hidden.GetProperty("results_visible").GetBoolean());

        await member.PutAsJsonAsync($"/polls/{id}/vote", new { option_ids = new[] { borsch } }, Ct);
        await member.PutAsJsonAsync($"/polls/{id}/vote", new { option_ids = new[] { borsch } }, Ct);
        var changed = await (await member.PutAsJsonAsync($"/polls/{id}/vote", new { option_ids = new[] { dumplings } }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal([0, 1], changed.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("votes").GetInt32()));
        Assert.All(changed.GetProperty("options").EnumerateArray(), o => Assert.Equal(JsonValueKind.Null, o.GetProperty("voters").ValueKind));
        Assert.Equal(1, await home.DbAsync(db => db.PollVotes.CountAsync(v => v.PollId == id, Ct)));

        var closed = await (await home.Owner.PostAsync($"/polls/{id}/close", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(dumplings, closed.GetProperty("winning_option_id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await member.PutAsJsonAsync($"/polls/{id}/vote", new { option_ids = new[] { borsch } }, Ct)).StatusCode);
        var task = await (await home.Owner.PostAsJsonAsync($"/polls/{id}/apply", new { target = "TASK" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Вареники", task.GetProperty("title").GetString());

        // Той самий результат — подією, покупкою або запланованим рецептом.
        var at = DateTimeOffset.UtcNow.AddDays(3);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await home.Owner.PostAsJsonAsync($"/polls/{id}/apply", new { target = "EVENT" }, Ct)).StatusCode);
        var ev = await (await home.Owner.PostAsJsonAsync($"/polls/{id}/apply", new { target = "EVENT", starts_at = at }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("Вареники", home.Location), (ev.GetProperty("title").GetString(), ev.GetProperty("location_id").GetGuid()));
        var item = await (await home.Owner.PostAsJsonAsync($"/polls/{id}/apply", new { target = "SHOPPING" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var list = await home.Owner.GetFromJsonAsync<JsonElement>($"/shopping-lists/{item.GetProperty("list_id").GetGuid()}", Ct);
        Assert.Equal(("Що готуємо в неділю?", "Вареники"), (list.GetProperty("title").GetString(), list.GetProperty("items")[0].GetProperty("name").GetString()));
        var recipe = await (await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/recipes", new { title = "Вареники з картоплею", servings = 4 }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        var planned = await (await home.Owner.PostAsJsonAsync($"/polls/{id}/apply", new { target = "RECIPE", starts_at = at, recipe_id = recipe.GetProperty("id").GetGuid() }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(recipe.GetProperty("id").GetGuid(), planned.GetProperty("recipe_id").GetGuid());
    }

    public void Dispose() => api.Dispose();
}
