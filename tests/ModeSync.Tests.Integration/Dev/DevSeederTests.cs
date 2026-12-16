using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using ModeSync.Api.Dev;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;
using ModeSync.Tests.Integration.Api;

namespace ModeSync.Tests.Integration.Dev;

public sealed class DevSeederTests(Containers containers) : IDisposable
{
    private readonly ApiFactory api = new(containers, "seed");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seeds_mockup_data_once_and_never_outside_development()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seed:Enabled"] = "true",
            ["Seed:OwnerEmail"] = "Owner@Example.com",
        }).Build();

        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        Assert.False(await DevSeeder.SeedAsync(db, new HostingEnvironment { EnvironmentName = Environments.Production }, config, TimeProvider.System, Ct));
        Assert.False(await db.Locations.AnyAsync(Ct));

        var development = new HostingEnvironment { EnvironmentName = Environments.Development };
        Assert.True(await DevSeeder.SeedAsync(db, development, config, TimeProvider.System, Ct));
        db.ChangeTracker.Clear();
        Assert.False(await DevSeeder.SeedAsync(db, development, config, TimeProvider.System, Ct));

        Assert.Equal(["Батьки", "Дача", "Квартира", "Офіс"], (await db.Locations.Select(l => l.Name).ToListAsync(Ct)).Order());
        Assert.Equal(6, await db.Users.CountAsync(Ct));
        var tasks = await db.Tasks.IgnoreQueryFilters().ToListAsync(Ct);
        Assert.True(tasks.Count >= 20);
        Assert.Contains(tasks, t => t.Type == TaskType.Recurring && t.AssigneeOrder == AssigneeOrder.Random);
        Assert.Contains(tasks, t => t.ZoneScope == ZoneScope.CustomPlace);
        Assert.All(tasks.Where(t => t.Type == TaskType.Recurring), t => Assert.NotNull(t.Recurrence()));
        Assert.Equal("#2563eb", await db.Locations.Where(l => l.Name == "Квартира").Select(l => l.Color).SingleAsync(Ct));
        Assert.True(await db.Users.AnyAsync(u => u.Email == "owner@example.com" && u.ActiveLocationId != null, Ct));
    }

    public void Dispose() => api.Dispose();
}
