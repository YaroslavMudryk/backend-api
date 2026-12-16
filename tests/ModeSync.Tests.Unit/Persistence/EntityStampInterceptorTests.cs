using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain;
using ModeSync.Infrastructure;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Tests.Unit.Persistence;

public class EntityStampInterceptorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Added_entity_gets_version_1_and_timestamps()
    {
        var (db, interceptor, _) = Create();
        var note = new Note();
        db.Add(note);

        interceptor.Stamp(db);

        Assert.Equal(1, note.Version);
        Assert.Equal(T0, note.CreatedAt);
        Assert.Equal(T0, note.UpdatedAt);
        Assert.Equal(7, note.Id.Version);
    }

    [Fact]
    public void Modified_entity_increments_version_by_exactly_one_and_sets_updated()
    {
        var (db, interceptor, time) = Create();
        var note = new Note { Version = 5, CreatedAt = T0, UpdatedAt = T0 };
        db.Attach(note);
        note.Text = "changed";
        time.Now = T0.AddMinutes(3);

        interceptor.Stamp(db);

        Assert.Equal(6, note.Version);
        Assert.Equal(T0.AddMinutes(3), note.UpdatedAt);
        Assert.Equal(T0, note.CreatedAt);
        Assert.Equal(EntityState.Modified, db.Entry(note).State);
    }

    [Fact]
    public void Unchanged_entity_keeps_version()
    {
        var (db, interceptor, _) = Create();
        var note = new Note { Version = 5 };
        db.Attach(note);

        interceptor.Stamp(db);

        Assert.Equal(5, note.Version);
    }

    [Fact]
    public void Removed_entity_becomes_soft_deleted()
    {
        var (db, interceptor, _) = Create();
        var note = new Note { Version = 2 };
        db.Attach(note);
        db.Remove(note);

        interceptor.Stamp(db);

        Assert.Equal(EntityState.Modified, db.Entry(note).State);
        Assert.Equal(T0, note.DeletedAt);
        Assert.Equal(3, note.Version);
    }

    [Fact]
    public void All_timestamps_are_timestamptz()
    {
        var (db, _, _) = Create();

        var columns = db.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) is var t && (t == typeof(DateTime) || t == typeof(DateTimeOffset)))
            .Select(p => p.GetColumnType());

        Assert.NotEmpty(columns);
        Assert.All(columns, c => Assert.Equal("timestamp with time zone", c));
    }

    private static (NoteDbContext, EntityStampInterceptor, FixedTime) Create()
    {
        var time = new FixedTime { Now = T0 };
        var user = new CurrentUser { UserId = Guid.CreateVersion7() };
        var options = new DbContextOptionsBuilder().UseNpgsql("Host=unused").UseModeSyncConventions().Options;
        return (new NoteDbContext(options, user), new EntityStampInterceptor(time, user), time);
    }

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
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
