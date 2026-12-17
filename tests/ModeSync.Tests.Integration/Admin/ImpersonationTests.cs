using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Admin;

public sealed partial class ImpersonationTests(Containers containers) : IDisposable
{
    private const string AdminEmail = "boot@example.com";

    private readonly ApiFactory api = new(containers, "imp_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Bootstrap:AdminEmail"] = AdminEmail },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Архітектурний: кожен ендпоінт запису, зокрема доданий пізніше, з токеном перегляду дає 403.</summary>
    [Fact]
    public async Task Every_write_endpoint_and_the_event_stream_refuse_a_view_token()
    {
        var home = await Household.CreateAsync(api);
        var (_, view) = await StartAsync(home.OwnerId);
        var writes = api.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m, e.RoutePattern.RawText!)))
            .Where(x => x.Method is not ("GET" or "HEAD" or "OPTIONS"))
            .Distinct().ToList();
        Assert.True(writes.Count > 100);

        foreach (var (method, pattern) in writes.Append(("GET", "/stream")))
        {
            var path = "/" + RouteParameter().Replace(pattern.TrimStart('/'), _ => home.Location.ToString());
            using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };
            var response = await view.SendAsync(request, Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden && body.Contains("impersonation_read_only", StringComparison.Ordinal), $"{method} {pattern}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Viewing_leaves_no_traces_and_sections_and_end_go_to_the_admin_journal()
    {
        var home = await Household.CreateAsync(api);
        var (author, _) = await home.MemberAsync(Domain.Locations.LocationRole.Member, "author");
        var announcement = (await (await author.PostAsJsonAsync($"/locations/{home.Location}/announcements", new { body = "Сантехнік у суботу" }, Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var activeBefore = await home.DbAsync(db => db.UserSessions.Where(s => s.UserId == home.OwnerId).Select(s => s.LastActiveAt).SingleAsync(Ct));
        var (admin, view) = await StartAsync(home.OwnerId);
        await home.DbAsync(db => db.UserSessions.Where(s => s.UserId == home.OwnerId).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastActiveAt, activeBefore.AddMinutes(-10)), Ct));

        var list = await view.GetFromJsonAsync<JsonElement>($"/locations/{home.Location}/announcements", Ct);
        Assert.Contains(list.EnumerateArray(), a => a.GetProperty("id").GetGuid() == announcement);
        await view.GetAsync("/whats-new", Ct);
        await view.GetAsync("/notifications", Ct);

        Assert.False(await home.DbAsync(db => db.AnnouncementReads.AnyAsync(r => r.UserId == home.OwnerId, Ct)));
        Assert.Equal(activeBefore.AddMinutes(-10), await home.DbAsync(db => db.UserSessions.Where(s => s.UserId == home.OwnerId).Select(s => s.LastActiveAt).SingleAsync(Ct)));
        Assert.Equal(HttpStatusCode.Forbidden, (await view.GetAsync("/admin/users", Ct)).StatusCode);

        var session = (await admin.GetFromJsonAsync<JsonElement>("/admin/impersonations", Ct))[0];
        Assert.Contains("GET /locations/{id:guid}/announcements", session.GetProperty("viewed_sections").EnumerateArray().Select(s => s.GetString()));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/admin/impersonations/{session.GetProperty("id")}/end", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await view.GetAsync("/me", Ct)).StatusCode);

        var actions = await home.DbAsync(db => db.AdminAuditLogs.Where(a => a.TargetUserId == home.OwnerId).Select(a => a.Action).ToListAsync(Ct));
        Assert.Equal(["user.impersonation.end", "user.impersonation.start"], actions.Order());
        Assert.False(await home.DbAsync(db => db.Notifications.AnyAsync(n => n.UserId == home.OwnerId && n.TypeKey != "announcement.created", Ct)));
    }

    [Fact]
    public async Task Session_needs_a_reason_lasts_at_most_an_hour_and_the_token_stops_working_when_it_expires()
    {
        var home = await Household.CreateAsync(api);
        var admin = await AdminAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync($"/admin/users/{home.OwnerId}/impersonate", new { minutes = 10 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync($"/admin/users/{home.OwnerId}/impersonate", new { reason = "Скарга", minutes = 61 }, Ct)).StatusCode);

        var (_, view) = await StartAsync(home.OwnerId);
        Assert.Equal(HttpStatusCode.OK, (await view.GetAsync("/me", Ct)).StatusCode);
        await home.DbAsync(db => db.AdminImpersonations.ExecuteUpdateAsync(s => s.SetProperty(x => x.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)), Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await view.GetAsync("/me", Ct)).StatusCode);
    }

    private async Task<(HttpClient Admin, HttpClient View)> StartAsync(Guid userId)
    {
        var admin = await AdminAsync();
        var started = await admin.PostAsJsonAsync($"/admin/users/{userId}/impersonate", new { reason = "Скарга на список покупок", minutes = 30 }, Ct);
        started.EnsureSuccessStatusCode();
        var view = api.CreateClient();
        view.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", (await started.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("access_token").GetString());
        return (admin, view);
    }

    private async Task<HttpClient> AdminAsync() => api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), "boot", AdminEmail));

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex RouteParameter();

    public void Dispose() => api.Dispose();
}
