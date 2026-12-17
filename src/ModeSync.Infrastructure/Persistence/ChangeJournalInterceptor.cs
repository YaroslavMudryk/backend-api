using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using ModeSync.Application;
using ModeSync.Domain;
using ModeSync.Domain.Announcements;
using ModeSync.Domain.Comments;
using ModeSync.Domain.Recipes;
using ModeSync.Domain.Shopping;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Sync;
using ModeSync.Domain.Tasks;
using StackExchange.Redis;

namespace ModeSync.Infrastructure.Persistence;

/// <summary>Подія для SSE, що йде між вузлами через Redis pub/sub.</summary>
public sealed record ChangeMessage(
    long Seq, string Type, string EntityType, Guid EntityId, Guid? LocationId, long Version, Guid? UserId, bool Restricted, Guid? RelatedUserId, JsonNode? Changes, DateTimeOffset At,
    Guid? SessionId = null)
{
    public static ChangeMessage From(EntityChange c) => new(
        c.Seq, c.Type, c.EntityType, c.EntityId, c.LocationId, c.Version, c.UserId, c.Restricted, c.RelatedUserId,
        c.Changes is null ? null : JsonNode.Parse(c.Changes), c.CreatedAt);

    /// <summary>Канали розділені по локаціях: <c>loc:{id}:events</c>.</summary>
    public static RedisChannel Channel(Guid? locationId) => RedisChannel.Literal($"loc:{locationId}:events");

    public static readonly RedisChannel AllChannels = RedisChannel.Pattern("loc:*:events");
}

/// <summary>
/// Після <see cref="EntityStampInterceptor"/> записує в <c>entity_changes</c> зміни справ, локацій, зон і учасників
/// (зміна підпункту, зони чи відповідального справи — як зміна справи), а після збереження розсилає їх через Redis.
/// Масові <c>ExecuteUpdate</c> журнал оминають.
/// </summary>
public sealed partial class ChangeJournalInterceptor(TimeProvider time, CurrentUser currentUser, IConnectionMultiplexer redis, ILogger<ChangeJournalInterceptor> logger)
    : SaveChangesInterceptor
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };

    private static readonly Dictionary<Type, string> Names = new()
    {
        [typeof(Location)] = "location",
        [typeof(Zone)] = "zone",
        [typeof(ZoneGroup)] = "zone_group",
        [typeof(LocationMember)] = "location_member",
        [typeof(TaskItem)] = "task",
        [typeof(Announcement)] = "announcement",
        [typeof(Poll)] = "poll",
        [typeof(Comment)] = "comment",
        [typeof(ShoppingList)] = "shopping_list",
        [typeof(ShoppingItem)] = "shopping_item",
        [typeof(Recipe)] = "recipe",
    };

    /// <summary>Поля, зміна яких — це стан локації (світло, тривога), а не її налаштування.</summary>
    private static readonly HashSet<string> StateFields =
    [
        nameof(Location.CurrentPowerState), nameof(Location.PowerStateChangedAt), nameof(Location.PowerStateManualUntil), nameof(Location.PowerScheduleUnavailable),
        nameof(Location.CurrentAlertState), nameof(Location.AlertStateChangedAt),
    ];

    private static readonly HashSet<string> Stamps = [nameof(Entity.Version), nameof(Entity.UpdatedAt), nameof(Entity.UpdatedBy), nameof(Entity.CreatedAt)];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Journal(eventData.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Journal(eventData.Context!);
        return ValueTask.FromResult(result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await PublishAsync(eventData.Context!);
        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        PublishAsync(eventData.Context!).GetAwaiter().GetResult();
        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Forget(eventData.Context!);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context!);
        return Task.CompletedTask;
    }

    private void Journal(DbContext context)
    {
        var now = time.GetUtcNow();
        var journaled = new HashSet<Guid>();
        var changes = new List<EntityChange>();
        foreach (var entry in context.ChangeTracker.Entries<Entity>().ToList())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified) || !Names.TryGetValue(entry.Entity.GetType(), out var name))
            {
                continue;
            }

            var deleted = entry.State == EntityState.Modified && entry.Entity.DeletedAt is not null && entry.Property(nameof(Entity.DeletedAt)).OriginalValue is null;
            var modified = entry.State == EntityState.Modified && !deleted
                ? entry.Properties.Where(p => p.IsModified && !Stamps.Contains(p.Metadata.Name) && !Equals(p.OriginalValue, p.CurrentValue)).ToList()
                : [];
            if (entry.State == EntityState.Modified && !deleted && modified.Count == 0)
            {
                continue;
            }

            var kind = entry.State == EntityState.Added ? "created" : deleted ? "deleted" : "updated";
            if (name == "location" && kind == "updated" && modified.All(p => StateFields.Contains(p.Metadata.Name)))
            {
                kind = "state_changed";
            }

            // Для створення — усі поля (old = null): клієнт відтворює запис із журналу без окремого запиту.
            changes.Add(Change(name, kind, entry.Entity, kind == "created" ? entry.Properties.Where(p => !Stamps.Contains(p.Metadata.Name)).ToList() : modified, now));
            journaled.Add(entry.Entity.Id);
        }

        // Підпункти, зони й відповідальні справи, варіанти й голоси, прочитання — частина батьківського запису:
        // для клієнта це «справа змінилась», «хтось проголосував», «хтось прочитав».
        var parents = context.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Select(e => e.Entity switch
            {
                TaskStep s => (s.TaskId, "updated"),
                TaskZone z => (z.TaskId, "updated"),
                TaskAssignee a => (a.TaskId, "updated"),
                PollOption o => (o.PollId, "updated"),
                PollVote v => (v.PollId, "voted"),
                AnnouncementRead r => (r.AnnouncementId, "read"),
                RecipeIngredient i => (i.RecipeId, "updated"),
                Reaction r => (r.TargetId, "reacted"),
                _ => (Guid.Empty, ""),
            })
            .Where(x => x.Item1 != Guid.Empty && !journaled.Contains(x.Item1)).Distinct();
        foreach (var (parentId, kind) in parents)
        {
            if (context.ChangeTracker.Entries<Entity>().FirstOrDefault(e => e.Entity.Id == parentId)?.Entity is { } parent && Names.TryGetValue(parent.GetType(), out var name))
            {
                changes.Add(Change(name, kind, parent, [], now));
                journaled.Add(parentId);
            }
        }

        context.AddRange(changes);
    }

    private EntityChange Change(string name, string kind, Entity entity, List<PropertyEntry> modified, DateTimeOffset now) => new()
    {
        Type = $"{name}.{kind}",
        EntityType = name,
        EntityId = entity.Id,
        LocationId = entity switch { Location l => l.Id, ILocationScoped s => s.LocationId, LocationMember m => m.LocationId, _ => null },
        Version = entity.Version,
        Changes = modified.Count == 0 ? null : JsonSerializer.Serialize(
            modified.ToDictionary(p => p.Metadata.GetColumnName(), p => new { old = p.EntityEntry.State == EntityState.Added ? null : p.OriginalValue, @new = p.CurrentValue }), Json),
        // Коментар до справи успадковує її видимість: права перевіряються при доставці.
        Restricted = entity is TaskItem { Visibility: not TaskVisibility.Shared } or Comment { TargetType: CommentTarget.Task }
            or ShoppingList { Visibility: ShoppingListVisibility.Private } or ShoppingItem,
        RelatedUserId = entity is LocationMember member ? member.UserId : null,
        UserId = currentUser.UserId,
        OpId = currentUser.OpId,
        DeviceId = currentUser.DeviceId,
        ClientTs = currentUser.ClientTs,
        CreatedAt = now,
    };

    private async Task PublishAsync(DbContext context)
    {
        var saved = context.ChangeTracker.Entries<EntityChange>().Where(e => e.State == EntityState.Unchanged).ToList();
        if (saved.Count == 0)
        {
            return;
        }

        try
        {
            var subscriber = redis.GetSubscriber();
            foreach (var entry in saved)
            {
                await subscriber.PublishAsync(ChangeMessage.Channel(entry.Entity.LocationId), JsonSerializer.Serialize(ChangeMessage.From(entry.Entity), Json));
            }
        }
        catch (RedisException e)
        {
            // Зміна вже збережена: клієнти доберуть її з Last-Event-ID чи /sync/changes.
            PublishFailed(logger, e);
        }
        finally
        {
            saved.ForEach(e => e.State = EntityState.Detached);
        }
    }

    private static void Forget(DbContext context)
    {
        foreach (var entry in context.ChangeTracker.Entries<EntityChange>().Where(e => e.State == EntityState.Added).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    [LoggerMessage(LogLevel.Warning, "Could not publish change events to Redis")]
    private static partial void PublishFailed(ILogger logger, Exception exception);
}
