using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Infrastructure.Calendar;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Calendar;

public sealed class GoogleCalendarTests : IDisposable
{
    private readonly FakeGoogleCalendar google = new();
    private readonly ApiFactory api;

    public GoogleCalendarTests(Containers containers) => api = new(containers, "gcal_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings =
        {
            ["Integrations:Google:ClientId"] = "calendar-client",
            ["Integrations:Google:ClientSecret"] = "secret",
            ["Integrations:Google:TokenKey"] = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)i).ToArray()),
            ["Integrations:Google:TokenUrl"] = "https://google.test/token",
            ["Integrations:Google:RevokeUrl"] = "https://google.test/revoke",
            ["Integrations:Google:BaseUrl"] = "https://google.test/calendar/v3/",
        },
        TestServices = s => s.AddHttpClient<GoogleCalendarClient>().ConfigurePrimaryHttpMessageHandler(() => google),
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Events_after_consent_are_created_updated_and_deleted_in_google_and_earlier_ones_never_go()
    {
        var (me, userId) = await Household.UserAsync(api, "gcal");
        var before = await CreateEventAsync(me, "Створена до згоди");

        var connected = await me.PostAsJsonAsync("/me/google-calendar/connect", new { code = "auth-code", redirect_uri = "https://app.test/cb" }, Ct);
        Assert.Equal(HttpStatusCode.OK, connected.StatusCode);
        var stored = await DbAsync(db => db.GoogleCalendarConnections.SingleAsync(c => c.UserId == userId, Ct));
        Assert.DoesNotContain("refresh-1", stored.RefreshToken, StringComparison.Ordinal);
        Assert.DoesNotContain("access-1", stored.AccessToken!, StringComparison.Ordinal);

        var after = await CreateEventAsync(me, "Лікар");
        await SyncAsync();
        Assert.Equal(["Лікар"], google.Events.Values.Select(e => e["summary"]!.GetValue<string>()));

        await me.PatchAsJsonAsync($"/events/{after}", new { title = "Лікар о 10:00" }, Ct);
        await me.PatchAsJsonAsync($"/events/{before}", new { title = "Все одно не йде" }, Ct);
        await SyncAsync();
        Assert.Equal(["Лікар о 10:00"], google.Events.Values.Select(e => e["summary"]!.GetValue<string>()));
        Assert.Equal(1, google.Inserts);

        await me.DeleteAsync($"/events/{after}", Ct);
        await SyncAsync();
        Assert.Empty(google.Events);
    }

    [Fact]
    public async Task Disconnect_keeps_or_removes_created_events_as_chosen()
    {
        var (keep, _) = await Household.UserAsync(api, "keep");
        var (remove, _) = await Household.UserAsync(api, "remove");
        foreach (var client in (HttpClient[])[keep, remove])
        {
            await client.PostAsJsonAsync("/me/google-calendar/connect", new { code = "auth-code", redirect_uri = "https://app.test/cb" }, Ct);
            await CreateEventAsync(client, client == keep ? "Лишити" : "Прибрати");
        }

        await SyncAsync();
        Assert.Equal(2, google.Events.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await keep.DeleteAsync("/me/google-calendar", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await remove.DeleteAsync("/me/google-calendar?remove_events=true", Ct)).StatusCode);

        Assert.Equal(["Лишити"], google.Events.Values.Select(e => e["summary"]!.GetValue<string>()));
        Assert.False((await keep.GetFromJsonAsync<JsonElement>("/me/google-calendar", Ct)).GetProperty("connected").GetBoolean());
        Assert.Equal(2, google.Revoked);
    }

    private static async Task<Guid> CreateEventAsync(HttpClient client, string title)
    {
        var response = await client.PostAsJsonAsync("/events", new { title, starts_at = DateTimeOffset.UtcNow.AddDays(2) }, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task SyncAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GoogleCalendarSync>().RunAsync(Ct);
    }

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }

    public void Dispose()
    {
        api.Dispose();
        google.Dispose();
    }

    /// <summary>Google OAuth і Calendar API в пам'яті.</summary>
    private sealed class FakeGoogleCalendar : HttpMessageHandler
    {
        private int next;

        public ConcurrentDictionary<string, JsonObject> Events { get; } = new();

        public int Inserts { get; private set; }

        public int Revoked { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/token")
            {
                return Json(new { access_token = "access-1", expires_in = 3600, refresh_token = "refresh-1" });
            }

            if (path == "/revoke")
            {
                Revoked++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            Assert.Equal("Bearer access-1", request.Headers.Authorization?.ToString());
            var id = path.Split("/events/").ElementAtOrDefault(1);
            if (request.Method == HttpMethod.Post)
            {
                var body = (await request.Content!.ReadFromJsonAsync<JsonObject>(cancellationToken))!;
                var eventId = $"g{Interlocked.Increment(ref next)}";
                (Events[eventId], Inserts) = (body, Inserts + 1);
                return Json(new { id = eventId });
            }

            if (id is null || !Events.ContainsKey(id))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Put)
            {
                Events[id] = (await request.Content!.ReadFromJsonAsync<JsonObject>(cancellationToken))!;
                return Json(new { id });
            }

            Events.TryRemove(id, out _);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }
}
