using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

public sealed class SharingTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "sharing");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions() => [.. Matrix.Keys];

    /// <summary>Дія → найменша роль, якій вона дозволена (розділ 8).</summary>
    private static readonly Dictionary<string, (LocationRole Min, Func<Ctx, HttpRequestMessage> Request)> Matrix = new()
    {
        ["view location"] = (LocationRole.Viewer, c => new(HttpMethod.Get, $"/locations/{c.Location}")),
        ["view members"] = (LocationRole.Viewer, c => new(HttpMethod.Get, $"/locations/{c.Location}/members")),
        ["view zone groups"] = (LocationRole.Viewer, c => new(HttpMethod.Get, $"/locations/{c.Location}/zone-groups")),
        ["my settings"] = (LocationRole.Viewer, c => Json(HttpMethod.Patch, $"/locations/{c.Location}/my-settings", new { is_pinned = true })),
        ["edit location"] = (LocationRole.Editor, c => Json(HttpMethod.Patch, $"/locations/{c.Location}", new { name = "Нова назва" })),
        ["add room"] = (LocationRole.Editor, c => Json(HttpMethod.Post, $"/locations/{c.Location}/zones", new { name = "Комора" })),
        ["rename room"] = (LocationRole.Editor, c => Json(HttpMethod.Patch, $"/locations/{c.Location}/zones/{c.Zone}", new { name = "Кухня-їдальня" })),
        ["delete room"] = (LocationRole.Editor, c => new(HttpMethod.Delete, $"/locations/{c.Location}/zones/{c.Zone}")),
        ["add zone group"] = (LocationRole.Editor, c => Json(HttpMethod.Post, $"/locations/{c.Location}/zone-groups", new { name = "Мокрі", zone_ids = (Guid[])[c.Zone] })),
        ["view invites"] = (LocationRole.Editor, c => new(HttpMethod.Get, $"/locations/{c.Location}/invites")),
        ["invite person"] = (LocationRole.Editor, c => Json(HttpMethod.Post, $"/locations/{c.Location}/invites", new { user_id = c.Outsider, role = "VIEWER" })),
        ["create invite link"] = (LocationRole.Editor, c => Json(HttpMethod.Post, $"/locations/{c.Location}/invite-links", new { kind = "EXISTING_USERS", role = "VIEWER" })),
        ["view join requests"] = (LocationRole.Editor, c => new(HttpMethod.Get, $"/locations/{c.Location}/join-requests")),
        ["remove viewer"] = (LocationRole.Editor, c => new(HttpMethod.Delete, $"/locations/{c.Location}/members/{c.Target}")),
        ["change role"] = (LocationRole.Owner, c => Json(HttpMethod.Patch, $"/locations/{c.Location}/members/{c.Target}", new { role = "MEMBER" })),
        ["transfer ownership"] = (LocationRole.Owner, c => Json(HttpMethod.Post, $"/locations/{c.Location}/transfer-ownership", new { user_id = c.Target })),
        ["delete location"] = (LocationRole.Owner, c => new(HttpMethod.Delete, $"/locations/{c.Location}")),
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Each_role_can_do_exactly_what_the_matrix_allows(string action)
    {
        var (min, request) = Matrix[action];
        var owner = await UserAsync();
        var outsider = await UserAsync();
        var target = await UserAsync();
        var actors = new Dictionary<LocationRole, User>
        {
            [LocationRole.Owner] = owner,
            [LocationRole.Editor] = await UserAsync(),
            [LocationRole.Member] = await UserAsync(),
            [LocationRole.Viewer] = await UserAsync(),
        };

        foreach (var (role, actor) in actors)
        {
            // Свіжа локація на кожну роль: дії на кшталт видалення не впливають на наступні перевірки.
            var location = await CreateLocationAsync(owner.Client);
            foreach (var (otherRole, other) in actors.Where(a => a.Key != LocationRole.Owner))
            {
                await AddMemberAsync(location.Id, other.Id, otherRole);
            }

            await AddMemberAsync(location.Id, target.Id, LocationRole.Viewer);
            var response = await actor.Client.SendAsync(request(new Ctx(location.Id, location.Zone, target.Id, outsider.Id)), Ct);

            if (role >= min)
            {
                Assert.True(response.IsSuccessStatusCode, $"{action} as {role}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
            }
            else
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal("location_role_required", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());
            }
        }

        // Хто не в локації, не дізнається навіть, що вона є.
        var foreign = await CreateLocationAsync(owner.Client);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.Client.SendAsync(request(new Ctx(foreign.Id, foreign.Zone, target.Id, outsider.Id)), Ct)).StatusCode);
    }

    [Fact]
    public async Task Personal_invite_is_accepted_once_and_an_expired_one_does_not_work()
    {
        var owner = await UserAsync();
        var olya = await UserAsync();
        var location = await CreateLocationAsync(owner.Client);

        var invite = await (await owner.Client.PostAsJsonAsync($"/locations/{location.Id}/invites", new { user_id = olya.Id, role = "EDITOR" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        var mine = await olya.Client.GetFromJsonAsync<JsonElement>("/invites", Ct);
        Assert.Equal("Квартира", Assert.Single(mine.EnumerateArray()).GetProperty("location_name").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await olya.Client.GetAsync($"/locations/{location.Id}", Ct)).StatusCode);

        var accept = await olya.Client.PostAsync($"/invites/{invite.GetProperty("id").GetGuid()}/accept", null, Ct);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        Assert.Equal("EDITOR", (await olya.Client.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}", Ct)).GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await olya.Client.PostAsync($"/invites/{invite.GetProperty("id").GetGuid()}/accept", null, Ct)).StatusCode);

        var ihor = await UserAsync();
        var late = await (await owner.Client.PostAsJsonAsync($"/locations/{location.Id}/invites", new { user_id = ihor.Id, role = "MEMBER" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct);
        await DbAsync(db => db.LocationInvites.IgnoreQueryFilters().Where(i => i.InviteeUserId == ihor.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));
        Assert.Equal(0, (await ihor.Client.GetFromJsonAsync<JsonElement>("/invites", Ct)).GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await ihor.Client.PostAsync($"/invites/{late.GetProperty("id").GetGuid()}/accept", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Editor_cannot_grant_owner_or_more_than_editor_and_cannot_invite_twice()
    {
        var owner = await UserAsync();
        var editor = await UserAsync();
        var guest = await UserAsync();
        var location = await CreateLocationAsync(owner.Client);
        await AddMemberAsync(location.Id, editor.Id, LocationRole.Editor);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await editor.Client.PostAsJsonAsync($"/locations/{location.Id}/invites", new { user_id = guest.Id, role = "OWNER" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await editor.Client.PostAsJsonAsync($"/locations/{location.Id}/invites", new { user_id = guest.Id, role = "EDITOR" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await editor.Client.PostAsJsonAsync($"/locations/{location.Id}/invites", new { user_id = guest.Id, role = "VIEWER" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await editor.Client.PostAsJsonAsync($"/locations/{location.Id}/invites", new { user_id = owner.Id, role = "VIEWER" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Link_works_until_max_uses_and_stops_when_revoked_or_expired()
    {
        var owner = await UserAsync();
        var location = await CreateLocationAsync(owner.Client);
        var first = await UserAsync();
        var second = await UserAsync();
        var third = await UserAsync();

        var link = await CreateLinkAsync(owner.Client, location.Id, new { kind = "EXISTING_USERS", role = "MEMBER", max_uses = 2, expires_in_days = 1 });
        var token = link.GetProperty("token").GetString()!;
        var preview = await api.CreateClient().GetFromJsonAsync<JsonElement>($"/join/{token.ToLowerInvariant()}", Ct);
        Assert.Equal("Квартира", preview.GetProperty("location_name").GetString());
        Assert.Equal("MEMBER", preview.GetProperty("role").GetString());

        Assert.Equal("JOINED", await JoinAsync(first.Client, token));
        Assert.Equal("ALREADY_MEMBER", await JoinAsync(first.Client, token));
        Assert.Equal("JOINED", await JoinAsync(second.Client, token));
        Assert.Equal(HttpStatusCode.NotFound, (await third.Client.PostAsync($"/join/{token}", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync($"/join/{token}", Ct)).StatusCode);

        var revoked = await CreateLinkAsync(owner.Client, location.Id, new { kind = "EXISTING_USERS", role = "VIEWER" });
        await owner.Client.DeleteAsync($"/locations/{location.Id}/invite-links/{revoked.GetProperty("id").GetGuid()}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await third.Client.PostAsync($"/join/{revoked.GetProperty("token").GetString()}", null, Ct)).StatusCode);

        var expired = await CreateLinkAsync(owner.Client, location.Id, new { kind = "EXISTING_USERS", role = "VIEWER" });
        var expiredId = expired.GetProperty("id").GetGuid();
        await DbAsync(db => db.LocationInviteLinks.IgnoreQueryFilters().Where(l => l.Id == expiredId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)), Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await third.Client.PostAsync($"/join/{expired.GetProperty("token").GetString()}", null, Ct)).StatusCode);

        var stored = await DbAsync(db => db.LocationInviteLinks.IgnoreQueryFilters().Select(l => l.TokenHash).ToListAsync(Ct));
        Assert.DoesNotContain(token, stored);
    }

    [Fact]
    public async Task External_link_lets_a_new_account_in_after_approval_and_existing_users_link_does_not()
    {
        var owner = await UserAsync();
        var location = await CreateLocationAsync(owner.Client);
        var existingOnly = await CreateLinkAsync(owner.Client, location.Id, new { kind = "EXISTING_USERS", role = "VIEWER" });
        var external = await CreateLinkAsync(owner.Client, location.Id, new { kind = "EXTERNAL", role = "MEMBER", max_uses = 2, note = "Бабуся й дідусь" });
        Assert.True(external.GetProperty("requires_approval").GetBoolean());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await owner.Client.PostAsJsonAsync($"/locations/{location.Id}/invite-links", new { kind = "EXTERNAL", role = "MEMBER" }, Ct)).StatusCode);

        // Бабуся вперше входить через Google вже після створення посилань.
        var granny = await UserAsync();
        var refused = await granny.Client.PostAsync($"/join/{existingOnly.GetProperty("token").GetString()}", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("PENDING_APPROVAL", await JoinAsync(granny.Client, external.GetProperty("token").GetString()!));
        Assert.Equal(HttpStatusCode.NotFound, (await granny.Client.GetAsync($"/locations/{location.Id}", Ct)).StatusCode);

        var request = Assert.Single((await owner.Client.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}/join-requests", Ct)).EnumerateArray());
        Assert.True(request.GetProperty("is_new_account").GetBoolean());
        Assert.Contains("…", request.GetProperty("email").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent,
            (await owner.Client.PostAsync($"/locations/{location.Id}/join-requests/{request.GetProperty("id").GetGuid()}/approve", null, Ct)).StatusCode);
        Assert.Equal("MEMBER", (await granny.Client.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}", Ct)).GetProperty("role").GetString());
    }

    [Fact]
    public async Task Owner_cannot_leave_without_transferring_and_the_location_always_has_an_owner()
    {
        var owner = await UserAsync();
        var olya = await UserAsync();
        var location = await CreateLocationAsync(owner.Client);
        await AddMemberAsync(location.Id, olya.Id, LocationRole.Member);

        var leave = await owner.Client.DeleteAsync($"/locations/{location.Id}/members/{owner.Id}", Ct);
        Assert.Equal(HttpStatusCode.Conflict, leave.StatusCode);
        Assert.Equal("owner_must_transfer", (await leave.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("error_code").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await owner.Client.PatchAsJsonAsync($"/locations/{location.Id}/members/{olya.Id}", new { role = "OWNER" }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PostAsJsonAsync($"/locations/{location.Id}/transfer-ownership", new { user_id = olya.Id }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Client.DeleteAsync($"/locations/{location.Id}/members/{olya.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/locations/{location.Id}/members/{owner.Id}", Ct)).StatusCode);

        var members = await olya.Client.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}/members", Ct);
        var only = Assert.Single(members.EnumerateArray());
        Assert.Equal("OWNER", only.GetProperty("role").GetString());

        // Список учасників: власник першим, далі за роллю.
        var viewer = await UserAsync();
        var editor = await UserAsync();
        await AddMemberAsync(location.Id, viewer.Id, LocationRole.Viewer);
        await AddMemberAsync(location.Id, editor.Id, LocationRole.Editor);
        var roles = (await olya.Client.GetFromJsonAsync<JsonElement>($"/locations/{location.Id}/members", Ct)).EnumerateArray()
            .Select(m => m.GetProperty("role").GetString());
        Assert.Equal(["OWNER", "EDITOR", "VIEWER"], roles);
    }

    [Fact]
    public async Task Search_finds_by_username_only_if_allowed_and_by_exact_email_always()
    {
        var me = await UserAsync();
        var olya = await UserAsync();
        var hidden = await UserAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.OK, (await olya.Client.PatchAsJsonAsync("/me", new { username = $"olya_{tag}" }, Ct)).StatusCode);
        await hidden.Client.PatchAsJsonAsync("/me", new { username = $"olya.hidden_{tag}", discoverable_by_username = false }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, (await hidden.Client.PatchAsJsonAsync("/me", new { username = $"other_{tag}" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await me.Client.PatchAsJsonAsync("/me", new { username = $"OLYA_{tag}" }, Ct)).StatusCode);

        var byName = (await me.Client.GetFromJsonAsync<JsonElement>($"/users/search?q=@olya", Ct)).EnumerateArray()
            .Where(u => u.GetProperty("username").GetString()!.EndsWith(tag, StringComparison.Ordinal)).ToList();
        var found = Assert.Single(byName);
        Assert.Equal(olya.Id, found.GetProperty("id").GetGuid());
        Assert.Equal($"{olya.Email[0]}…{olya.Email[olya.Email.IndexOf('@') - 1]}@example.com", found.GetProperty("email_masked").GetString());

        var byEmail = await me.Client.GetFromJsonAsync<JsonElement>($"/users/search?q={hidden.Email.ToUpperInvariant()}", Ct);
        Assert.Equal(hidden.Id, Assert.Single(byEmail.EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await me.Client.GetAsync("/users/search?q=ol", Ct)).StatusCode);
    }

    [Fact]
    public async Task Alias_is_seen_only_by_its_author_and_location_alias_wins_over_global()
    {
        var owner = await UserAsync();
        var olya = await UserAsync();
        var viewer = await UserAsync();
        var stranger = await UserAsync();
        var flat = await CreateLocationAsync(owner.Client);
        var dacha = await CreateLocationAsync(owner.Client);
        foreach (var location in (Guid[])[flat.Id, dacha.Id])
        {
            await AddMemberAsync(location, olya.Id, LocationRole.Member);
            await AddMemberAsync(location, viewer.Id, LocationRole.Viewer);
        }

        // Глядач теж задає собі псевдо.
        Assert.Equal(HttpStatusCode.OK, (await viewer.Client.PutAsJsonAsync($"/me/aliases/{olya.Id}", new { alias = "Сестра" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PutAsJsonAsync($"/me/aliases/{olya.Id}", new { alias = "Оленка" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.Client.PutAsJsonAsync($"/me/aliases/{olya.Id}", new { alias = "Дачниця", location_id = dacha.Id }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.PutAsJsonAsync($"/me/aliases/{stranger.Id}", new { alias = "Хтось" }, Ct)).StatusCode);

        Assert.Equal(("Оленка", "Дачниця"), (await AliasOfAsync(owner, flat.Id, olya.Id), await AliasOfAsync(owner, dacha.Id, olya.Id)));
        Assert.Equal("Сестра", await AliasOfAsync(viewer, dacha.Id, olya.Id));
        Assert.Null(await AliasOfAsync(olya, flat.Id, olya.Id));
        Assert.Equal(2, (await owner.Client.GetFromJsonAsync<JsonElement>("/me/aliases", Ct)).GetArrayLength());

        var olyaRow = (await owner.Client.GetFromJsonAsync<JsonElement>($"/locations/{flat.Id}/members", Ct)).EnumerateArray().Single(m => m.GetProperty("user_id").GetGuid() == olya.Id);
        Assert.False(string.IsNullOrEmpty(olyaRow.GetProperty("display_name").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/me/aliases/{olya.Id}?location_id={dacha.Id}", Ct)).StatusCode);
        Assert.Equal("Оленка", await AliasOfAsync(owner, dacha.Id, olya.Id));
    }

    private static async Task<string?> AliasOfAsync(User viewer, Guid locationId, Guid target)
    {
        var members = await viewer.Client.GetFromJsonAsync<JsonElement>($"/locations/{locationId}/members", Ct);
        var row = members.EnumerateArray().Single(m => m.GetProperty("user_id").GetGuid() == target);
        return row.GetProperty("alias").ValueKind == JsonValueKind.Null ? null : row.GetProperty("alias").GetString();
    }

    private static async Task<string> JoinAsync(HttpClient client, string token)
    {
        var response = await client.PostAsync($"/join/{token}", null, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString()!;
    }

    private static async Task<JsonElement> CreateLinkAsync(HttpClient client, Guid locationId, object body)
    {
        var response = await client.PostAsJsonAsync($"/locations/{locationId}/invite-links", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static async Task<(Guid Id, Guid Zone)> CreateLocationAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/locations", new { name = "Квартира", template = "APARTMENT" }, Ct);
        var location = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (location.GetProperty("id").GetGuid(), location.GetProperty("zones")[0].GetProperty("id").GetGuid());
    }

    private Task AddMemberAsync(Guid locationId, Guid userId, LocationRole role) => DbAsync(db =>
    {
        db.LocationMembers.Add(new LocationMember { LocationId = locationId, UserId = userId, Role = role, JoinedAt = DateTimeOffset.UtcNow });
        return db.SaveChangesAsync(Ct);
    });

    private async Task<User> UserAsync()
    {
        var subject = Guid.NewGuid().ToString("N");
        var email = $"{subject}@example.com";
        var client = api.CreateClient();
        var tokens = await FakeGoogle.SignInAsync(client, subject, email);
        var id = await DbAsync(db => db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct));
        return new User(id, email, client.As(tokens));
    }

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    private static HttpRequestMessage Json(HttpMethod method, string url, object body) => new(method, url) { Content = JsonContent.Create(body) };

    public void Dispose() => api.Dispose();

    private sealed record User(Guid Id, string Email, HttpClient Client);

    private sealed record Ctx(Guid Location, Guid Zone, Guid Target, Guid Outsider);
}
