using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Stream;

public sealed class StreamTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "stream_" + Guid.NewGuid().ToString("N")[..10])
    {
        Settings = { ["Stream:MaxConnectionsPerUser"] = "2", ["Stream:HeartbeatSeconds"] = "1" },
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Task_change_reaches_another_member_within_a_second_but_not_an_outsider()
    {
        var (owner, member, outsider, location) = await HouseholdAsync();
        await using var memberStream = await SseListener.OpenAsync(member);
        await using var outsiderStream = await SseListener.OpenAsync(outsider);

        var watch = Stopwatch.StartNew();
        var task = await CreateTaskAsync(owner, location, "Винести сміття", "SHARED");
        var seen = await memberStream.NextAsync(e => e.Type == "task.created");

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{watch.ElapsedMilliseconds} ms");
        Assert.Equal(task, seen.Data.GetProperty("entity_id").GetGuid());
        Assert.Equal(location, seen.Data.GetProperty("location_id").GetGuid());
        Assert.Null(await outsiderStream.TryNextAsync(e => e.Type.StartsWith("task.", StringComparison.Ordinal), TimeSpan.FromSeconds(1.5)));
    }

    [Fact]
    public async Task Private_task_does_not_reach_other_members()
    {
        var (owner, member, _, location) = await HouseholdAsync();
        await using var ownerStream = await SseListener.OpenAsync(owner);
        await using var memberStream = await SseListener.OpenAsync(member);

        var secret = await CreateTaskAsync(owner, location, "Подарунок", "PRIVATE");
        var shared = await CreateTaskAsync(owner, location, "Купити хліб", "SHARED");

        Assert.Equal(secret, (await ownerStream.NextAsync(e => e.Type == "task.created")).Data.GetProperty("entity_id").GetGuid());
        Assert.Equal(shared, (await memberStream.NextAsync(e => e.Type == "task.created")).Data.GetProperty("entity_id").GetGuid());
    }

    [Fact]
    public async Task Reconnect_with_last_event_id_delivers_missed_events()
    {
        var (owner, member, _, location) = await HouseholdAsync();
        string lastId;
        await using (var first = await SseListener.OpenAsync(member))
        {
            await CreateTaskAsync(owner, location, "Перша", "SHARED");
            lastId = (await first.NextAsync(e => e.Type == "task.created")).Id!;
        }

        var missed = await CreateTaskAsync(owner, location, "Пропущена", "SHARED");
        await using var second = await SseListener.OpenAsync(member, lastId);

        Assert.Equal(missed, (await second.NextAsync(e => e.Type == "task.created")).Data.GetProperty("entity_id").GetGuid());
    }

    [Fact]
    public async Task Connections_per_user_are_limited_and_query_token_works()
    {
        var (owner, _, _, _) = await HouseholdAsync();
        await using var one = await SseListener.OpenAsync(owner);
        var token = owner.DefaultRequestHeaders.Authorization!.Parameter;
        var anonymous = api.CreateClient();
        await using var two = await SseListener.OpenAsync(anonymous, path: $"/stream?access_token={token}");

        using var third = await owner.GetAsync("/stream", HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
    }

    [Fact]
    public async Task New_member_starts_receiving_location_events()
    {
        var (owner, _, outsider, location) = await HouseholdAsync();
        await using var stream = await SseListener.OpenAsync(outsider);
        var outsiderId = await DbAsync(db => db.Users.Where(u => u.Email.StartsWith("out")).Select(u => u.Id).SingleAsync(Ct));

        await DbAsync(async db =>
        {
            db.LocationMembers.Add(new LocationMember { LocationId = location, UserId = outsiderId, Role = LocationRole.Member, JoinedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync(Ct);
        });
        await stream.NextAsync(e => e.Type == "location_member.created");
        var task = await CreateTaskAsync(owner, location, "Для новенького", "SHARED");

        Assert.Equal(task, (await stream.NextAsync(e => e.Type == "task.created")).Data.GetProperty("entity_id").GetGuid());
    }

    public void Dispose() => api.Dispose();

    private async Task<(HttpClient Owner, HttpClient Member, HttpClient Outsider, Guid Location)> HouseholdAsync()
    {
        var owner = await UserAsync("own");
        var member = await UserAsync("mem");
        var outsider = await UserAsync("out");
        var created = await owner.PostAsJsonAsync("/locations", new { name = "Квартира", template = "EMPTY" }, Ct);
        var location = (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await DbAsync(async db =>
        {
            var memberId = await db.Users.Where(u => u.Email.StartsWith("mem")).Select(u => u.Id).SingleAsync(Ct);
            db.LocationMembers.Add(new LocationMember { LocationId = location, UserId = memberId, Role = LocationRole.Member, JoinedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync(Ct);
        });
        return (owner, member, outsider, location);
    }

    private async Task<HttpClient> UserAsync(string prefix)
    {
        var subject = prefix + Guid.NewGuid().ToString("N")[..8];
        return api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com"));
    }

    private static async Task<Guid> CreateTaskAsync(HttpClient client, Guid location, string title, string visibility)
    {
        var response = await client.PostAsJsonAsync("/tasks", new { location_id = location, title, visibility, due_preset = "TODAY" }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }
}
