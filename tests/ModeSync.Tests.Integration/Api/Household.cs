using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModeSync.Domain.Locations;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Api;

/// <summary>Локація з власником і учасниками потрібних ролей — для тестів спільних модулів.</summary>
public sealed class Household
{
    private readonly ApiFactory api;

    private Household(ApiFactory api, HttpClient owner, Guid ownerId, Guid location) => (this.api, Owner, OwnerId, Location) = (api, owner, ownerId, location);

    public HttpClient Owner { get; }

    public Guid OwnerId { get; }

    public Guid Location { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Household> CreateAsync(ApiFactory api)
    {
        var (owner, ownerId) = await UserAsync(api, "owner");
        var created = await owner.PostAsJsonAsync("/locations", new { name = "Квартира", template = "EMPTY" }, Ct);
        return new(api, owner, ownerId, (await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid());
    }

    public static async Task<(HttpClient Client, Guid UserId)> UserAsync(ApiFactory api, string prefix)
    {
        var subject = prefix + Guid.NewGuid().ToString("N")[..8];
        var client = api.CreateClient().As(await FakeGoogle.SignInAsync(api.CreateClient(), subject, $"{subject}@example.com"));
        var id = (await client.GetFromJsonAsync<JsonElement>("/me", Ct)).GetProperty("id").GetGuid();
        return (client, id);
    }

    /// <summary>Новий користувач у локації з роллю <paramref name="role"/>.</summary>
    public async Task<(HttpClient Client, Guid UserId)> MemberAsync(LocationRole role, string prefix = "member")
    {
        var (client, id) = await UserAsync(api, prefix);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        db.LocationMembers.Add(new LocationMember { LocationId = Location, UserId = id, Role = role, JoinedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(Ct);
        return (client, id);
    }

    public async Task<T> DbAsync<T>(Func<ModeSyncDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>());
    }
}
