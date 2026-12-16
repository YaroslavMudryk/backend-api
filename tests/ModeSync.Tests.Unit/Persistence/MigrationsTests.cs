using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Unit.Persistence;

public class MigrationsTests
{
    [Fact]
    public void Model_has_no_changes_without_a_migration()
    {
        var options = new DbContextOptionsBuilder().UseNpgsql("Host=unused").UseModeSyncConventions().Options;
        using var db = new ModeSyncDbContext(options, new CurrentUser());

        Assert.False(db.Database.HasPendingModelChanges(), "Модель змінилась: dotnet ef migrations add <Назва> (див. README).");
    }
}
