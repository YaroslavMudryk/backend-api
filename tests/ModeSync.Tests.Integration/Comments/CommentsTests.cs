using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ModeSync.Domain.Locations;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Comments;

public sealed class CommentsTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "comments_" + Guid.NewGuid().ToString("N")[..10]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Comment_with_attachment_is_rejected_and_html_stays_plain_text()
    {
        var home = await Household.CreateAsync(api);
        var task = await TaskAsync(home, "SHARED");

        var withFile = await home.Owner.PostAsJsonAsync($"/tasks/{task}/comments", new { body = "Фото", attachments = new[] { new { url = "https://x/y.jpg" } } }, Ct);
        var tooLong = await home.Owner.PostAsJsonAsync($"/tasks/{task}/comments", new { body = new string('а', 2001) }, Ct);
        var html = await home.Owner.PostAsJsonAsync($"/tasks/{task}/comments", new { body = "<script>alert(1)</script> купив" }, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, withFile.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.Created, html.StatusCode);
        var raw = await html.Content.ReadAsStringAsync(Ct);
        Assert.Equal("application/json", html.Content.Headers.ContentType?.MediaType);
        Assert.Equal("<script>alert(1)</script> купив", JsonElement.Parse(raw).GetProperty("body").GetString());
    }

    [Fact]
    public async Task Comments_follow_the_users_sort_setting()
    {
        var home = await Household.CreateAsync(api);
        var task = await TaskAsync(home, "SHARED");
        foreach (var body in (string[])["Перший", "Другий", "Третій"])
        {
            await home.Owner.PostAsJsonAsync($"/tasks/{task}/comments", new { body }, Ct);
        }

        Assert.Equal(["Перший", "Другий", "Третій"], await BodiesAsync(home.Owner, $"/tasks/{task}/comments"));
        await home.Owner.PatchAsJsonAsync("/me", new { comment_sort = "NEWEST_FIRST" }, Ct);
        Assert.Equal(["Третій", "Другий", "Перший"], await BodiesAsync(home.Owner, $"/tasks/{task}/comments"));
        Assert.Equal(["Перший", "Другий", "Третій"], await BodiesAsync(home.Owner, $"/tasks/{task}/comments?order=OLDEST_FIRST"));
    }

    [Fact]
    public async Task Same_request_sets_and_removes_a_reaction()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var created = await home.Owner.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Код домофона 4521" }, Ct);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var set = await (await member.PostAsync($"/announcements/{id}/reactions/HEART", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        await member.PostAsync($"/announcements/{id}/reactions/thumbs_up", null, Ct);
        var removed = await (await member.PostAsync($"/announcements/{id}/reactions/HEART", null, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(("HEART", 1, true), (set[0].GetProperty("emoji").GetString(), set[0].GetProperty("count").GetInt32(), set[0].GetProperty("mine").GetBoolean()));
        Assert.Equal(["THUMBS_UP"], removed.EnumerateArray().Select(r => r.GetProperty("emoji").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await member.PostAsync($"/announcements/{id}/reactions/ROCKET", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Comments_on_a_private_task_are_hidden_like_the_task()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var task = await TaskAsync(home, "PRIVATE");
        var comment = await (await home.Owner.PostAsJsonAsync($"/tasks/{task}/comments", new { body = "Сюрприз" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"/tasks/{task}/comments", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.DeleteAsync($"/comments/{comment.GetProperty("id").GetGuid()}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.PostAsync($"/comments/{comment.GetProperty("id").GetGuid()}/reactions/HEART", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Author_edits_own_comment_and_editor_moderates()
    {
        var home = await Household.CreateAsync(api);
        var (member, _) = await home.MemberAsync(LocationRole.Member);
        var (other, _) = await home.MemberAsync(LocationRole.Member, "other");
        var task = await TaskAsync(home, "SHARED");
        var id = (await (await member.PostAsJsonAsync($"/tasks/{task}/comments", new { body = "Куплю завтра" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();

        var edited = await (await member.PatchAsJsonAsync($"/comments/{id}", new { body = "Куплю сьогодні" }, Ct)).Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.NotEqual(JsonValueKind.Null, edited.GetProperty("edited_at").ValueKind);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PatchAsJsonAsync($"/comments/{id}", new { body = "Ні" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.DeleteAsync($"/comments/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await home.Owner.DeleteAsync($"/comments/{id}", Ct)).StatusCode);
        Assert.Empty((await member.GetFromJsonAsync<JsonElement>($"/tasks/{task}/comments", Ct)).EnumerateArray());
    }

    public void Dispose() => api.Dispose();

    private static async Task<Guid> TaskAsync(Household home, string visibility)
    {
        var response = await home.Owner.PostAsJsonAsync("/tasks", new { location_id = home.Location, title = "Купити фільтр", visibility }, Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static async Task<List<string?>> BodiesAsync(HttpClient client, string url) =>
        [.. (await client.GetFromJsonAsync<JsonElement>(url, Ct)).EnumerateArray().Select(c => c.GetProperty("body").GetString())];
}
