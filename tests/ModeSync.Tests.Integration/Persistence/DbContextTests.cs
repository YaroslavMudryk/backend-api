using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ModeSync.Application;
using ModeSync.Domain;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Integration.Persistence;

public class DbContextTests(Containers containers)
{
    private static readonly Guid LocationA = Guid.CreateVersion7();
    private static readonly Guid LocationB = Guid.CreateVersion7();

    [Fact]
    public async Task User_of_location_A_does_not_see_location_B_entity_even_by_id()
    {
        var ct = TestContext.Current.CancellationToken;
        var noteB = new Note { LocationId = LocationB, Text = "B" };
        await using (var db = await NotesDb(new CurrentUser { LocationIds = [LocationB] }))
        {
            db.Add(noteB);
            await db.SaveChangesAsync(ct);
        }

        await using var asUserA = await NotesDb(new CurrentUser { LocationIds = [LocationA] });

        Assert.Null(await asUserA.Set<Note>().FirstOrDefaultAsync(n => n.Id == noteB.Id, ct));
        Assert.Null(await asUserA.Set<Note>().FindAsync([noteB.Id], ct));
    }

    [Fact]
    public async Task Soft_deleted_entity_is_hidden_but_visible_with_IgnoreQueryFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = new CurrentUser { LocationIds = [LocationA] };
        var note = new Note { LocationId = LocationA, Text = "to delete" };
        await using (var db = await NotesDb(user))
        {
            db.Add(note);
            await db.SaveChangesAsync(ct);
            db.Remove(note);
            await db.SaveChangesAsync(ct);
        }

        await using var read = await NotesDb(user);

        Assert.Null(await read.Set<Note>().FirstOrDefaultAsync(n => n.Id == note.Id, ct));
        var deleted = await read.Set<Note>().IgnoreQueryFilters([ModeSyncDbContext.SoftDeleteFilter])
            .SingleAsync(n => n.Id == note.Id, ct);
        Assert.NotNull(deleted.DeletedAt);
        Assert.Equal(2, deleted.Version);
    }

    [Fact]
    public async Task Stale_version_update_throws_concurrency_conflict()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = new CurrentUser { LocationIds = [LocationA] };
        var note = new Note { LocationId = LocationA, Text = "v1" };
        await using (var db = await NotesDb(user))
        {
            db.Add(note);
            await db.SaveChangesAsync(ct);
        }

        await using var first = await NotesDb(user);
        await using var second = await NotesDb(user);
        var a = await first.Set<Note>().SingleAsync(n => n.Id == note.Id, ct);
        var b = await second.Set<Note>().SingleAsync(n => n.Id == note.Id, ct);
        a.Text = "first";
        await first.SaveChangesAsync(ct);
        b.Text = "second";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(ct));
        Assert.Equal(2, a.Version);
    }

    [Fact]
    public async Task Migrations_apply_to_empty_database_and_roll_back()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = Options("migrations");
        await using var db = new ModeSyncDbContext(options, new CurrentUser());

        await db.Database.MigrateAsync(ct);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
        Assert.False(db.Database.HasPendingModelChanges());

        await db.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase, cancellationToken: ct);
        Assert.Empty(await db.Database.GetAppliedMigrationsAsync(ct));
    }

    private async Task<NoteDbContext> NotesDb(CurrentUser user)
    {
        var db = new NoteDbContext(Options("notes", user), user);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private DbContextOptions Options(string database, CurrentUser? user = null) =>
        new DbContextOptionsBuilder()
            .UseNpgsql(containers.ConnectionString(database))
            .UseModeSyncConventions()
            .AddInterceptors(new EntityStampInterceptor(TimeProvider.System, user ?? new CurrentUser()))
            .Options;
}

public sealed class Note : Entity, ILocationScoped
{
    public Guid LocationId { get; set; }

    public string Text { get; set; } = "";
}

public sealed class NoteDbContext(DbContextOptions options, CurrentUser user) : ModeSyncDbContext(options, user)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Note>();
        base.OnModelCreating(modelBuilder);
    }
}
