using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModeSync.Api.Locations;
using ModeSync.Api.Tasks;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Sync;
using ModeSync.Domain.Tasks;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Api.Sync;

public enum SyncAction
{
    Create,
    Update,
    Delete,
    Complete,
}

/// <summary>Офлайн-операція: лише змінені поля й версія, від якої редагували.</summary>
public sealed record SyncOpRequest(Guid? OpId, string? EntityType, Guid? EntityId, SyncAction? Action, long? BaseVersion, JsonObject? Fields, DateTimeOffset? ClientTs);

public sealed record SyncOpsRequest(Guid? DeviceId, IReadOnlyList<SyncOpRequest>? Ops);

public sealed record SyncOpResult(Guid OpId, SyncOpStatus Status, Guid? EntityId, long? Version, Guid? ConflictId, string? ErrorCode);

public sealed record SyncOpsResponse(IReadOnlyList<SyncOpResult> Results, long Cursor);

public sealed record SyncChangesResponse(IReadOnlyList<ChangeMessage> Changes, long Cursor, bool HasMore, bool ResyncRequired);

public sealed record SyncConflictResponse(
    Guid Id, string EntityType, Guid EntityId, Guid? LocationId, Guid UserId, SyncConflictKind Kind, IReadOnlyList<string> Fields,
    JsonNode? BaseValues, JsonNode? ServerValues, JsonNode? ClientValues, SyncConflictStatus Status, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt);

public sealed record ResolveConflictRequest(SyncResolution? Resolution, JsonObject? Values);

/// <summary>
/// Серверна частина офлайн-режиму (розділ 11): пакет операцій з ідемпотентністю за <c>op_id</c>, злиття по полях
/// з журналом змін як базою, конфлікти тексту й грошей — лише вручну; довантаження змін за курсором <c>seq</c>.
/// </summary>
public static class SyncEndpoints
{
    public const int MaxOpsPerWindow = 500;

    public static readonly TimeSpan OpsWindow = TimeSpan.FromSeconds(5);

    /// <summary>Поля справи, що синхронізуються операціями, і як їх зливати. Решта (зони, відповідальні, підпункти) — через REST.</summary>
    public static readonly IReadOnlyDictionary<string, SyncFieldKind> TaskFields = new Dictionary<string, SyncFieldKind>
    {
        ["title"] = SyncFieldKind.Text,
        ["description"] = SyncFieldKind.Text,
        ["place_text"] = SyncFieldKind.Text,
        ["scope_label"] = SyncFieldKind.Text,
        ["visibility"] = SyncFieldKind.Setting,
        ["requires_power"] = SyncFieldKind.Setting,
        ["allowed_during_alert"] = SyncFieldKind.Setting,
        ["is_emergency_action"] = SyncFieldKind.Setting,
        ["due_preset"] = SyncFieldKind.Setting,
        ["due_date"] = SyncFieldKind.Setting,
        ["due_time"] = SyncFieldKind.Setting,
        ["schedule_type"] = SyncFieldKind.Setting,
        ["schedule_interval"] = SyncFieldKind.Setting,
        ["schedule_weekdays"] = SyncFieldKind.Setting,
        ["schedule_month_day"] = SyncFieldKind.Setting,
        ["schedule_month_weekday"] = SyncFieldKind.Setting,
        ["schedule_anchor"] = SyncFieldKind.Setting,
        ["schedule_until"] = SyncFieldKind.Setting,
        ["recurrence_rule"] = SyncFieldKind.Setting,
    };

    public static void MapSyncEndpoints(this RouteGroupBuilder api)
    {
        var sync = api.MapGroup("/sync").WithTags("Sync");
        sync.MapPost("/ops", Ops);
        sync.MapGet("/changes", Changes);
        sync.MapGet("/conflicts", Conflicts);
        sync.MapPost("/conflicts/{id:guid}/resolve", Resolve);
    }

    private static async Task<SyncOpsResponse> Ops(
        SyncOpsRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, IConnectionMultiplexer redis, IOptions<JsonOptions> json, CancellationToken ct)
    {
        var ops = request.Ops ?? throw LocationAccess.Invalid("ops", "required");
        await CountOpsAsync(redis, me.UserId!.Value, ops.Count, time);
        var results = new List<SyncOpResult>();
        foreach (var op in ops)
        {
            results.Add(await ApplyAsync(op, request.DeviceId, db, me, time, json.Value.SerializerOptions, ct));
            db.ChangeTracker.Clear();
        }

        (me.OpId, me.DeviceId, me.ClientTs) = (null, null, null);
        return new(results, await db.EntityChanges.MaxAsync(c => (long?)c.Seq, ct) ?? 0);
    }

    /// <summary>Не більше 500 операцій на 5 с на користувача, на всіх вузлах.</summary>
    private static async Task CountOpsAsync(IConnectionMultiplexer redis, Guid userId, int count, TimeProvider time)
    {
        if (count > MaxOpsPerWindow)
        {
            throw LocationAccess.Invalid("ops", "max_500");
        }

        try
        {
            var window = time.GetUtcNow().ToUnixTimeSeconds() / (long)OpsWindow.TotalSeconds;
            var key = $"sync-ops:{userId}:{window}";
            var used = await redis.GetDatabase().StringIncrementAsync(key, count);
            await redis.GetDatabase().KeyExpireAsync(key, OpsWindow * 2);
            if (used > MaxOpsPerWindow)
            {
                throw new AppException(ErrorKind.TooManyRequests, "sync_rate_limited");
            }
        }
        catch (RedisException)
        {
            // Без Redis ліміт не рахуємо: краще прийняти зміни, ніж загубити.
        }
    }

    private static async Task<SyncOpResult> ApplyAsync(
        SyncOpRequest op, Guid? deviceId, ModeSyncDbContext db, CurrentUser me, TimeProvider time, JsonSerializerOptions json, CancellationToken ct)
    {
        var opId = op.OpId ?? throw LocationAccess.Invalid("op_id", "required");
        if (await db.SyncOps.AsNoTracking().SingleOrDefaultAsync(o => o.OpId == opId, ct) is { } done)
        {
            return done.UserId == me.UserId ? Result(done) : throw LocationAccess.Invalid("op_id", "taken");
        }

        (me.OpId, me.DeviceId, me.ClientTs) = (opId, deviceId, op.ClientTs);
        SyncOp record;
        try
        {
            record = op.EntityType switch
            {
                "task" => await TaskOpAsync(op, db, me, time, json, ct),
                _ => throw LocationAccess.Invalid("entity_type", "not_syncable"),
            };
        }
        catch (AppException e)
        {
            db.ChangeTracker.Clear();
            record = new SyncOp { Status = SyncOpStatus.Rejected, EntityId = op.EntityId, ErrorCode = e.ErrorCode };
        }

        (record.OpId, record.UserId, record.CreatedAt) = (opId, me.UserId!.Value, time.GetUtcNow());
        db.SyncOps.Add(record);
        await db.SaveChangesAsync(ct);
        return Result(record);
    }

    private static async Task<SyncOp> TaskOpAsync(SyncOpRequest op, ModeSyncDbContext db, CurrentUser me, TimeProvider time, JsonSerializerOptions json, CancellationToken ct)
    {
        var id = op.EntityId ?? throw LocationAccess.Invalid("entity_id", "required");
        var fields = op.Fields ?? [];
        if (fields.Select(f => f.Key).FirstOrDefault(k => !TaskFields.ContainsKey(k) && !(op.Action == SyncAction.Create && k is "location_id" or "zone_scope" or "zone_ids" or "steps" or "type")) is { } unknown)
        {
            throw LocationAccess.Invalid(unknown, "not_syncable");
        }

        if (op.Action == SyncAction.Create)
        {
            if (await db.Tasks.IgnoreQueryFilters().AnyAsync(t => t.Id == id, ct))
            {
                // Той самий id уже створено (повтор без збереженого op_id): нічого не дублюємо.
                return Applied(await db.Tasks.IgnoreQueryFilters().Where(t => t.Id == id).Select(t => t.Version).SingleAsync(ct), id);
            }

            var created = await TaskEndpoints.CreateAsync(fields.Deserialize<TaskRequest>(json)!, id, db, me, time, ct);
            return Applied(created.Version, id);
        }

        var task = await db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.SoftDeleteFilter]).AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct)
            ?? throw new AppException(ErrorKind.NotFound, "task_not_found");
        var baseVersion = op.BaseVersion ?? throw LocationAccess.Invalid("base_version", "required");
        var history = await HistoryAsync(db, id, baseVersion, task.Version, ct);

        if (task.DeletedAt is not null)
        {
            return op.Action == SyncAction.Delete ? Applied(task.Version, id)
                : await ConflictAsync(db, me, time, task, SyncConflictKind.EditDeleted, [.. fields.Select(f => f.Key)], history, fields, json, ct);
        }

        switch (op.Action)
        {
            case SyncAction.Delete:
                if (history.Changed.Count > 0)
                {
                    return await ConflictAsync(db, me, time, task, SyncConflictKind.DeleteEdited, [.. history.Changed], history, [], json, ct);
                }

                await TaskEndpoints.Delete(id, db, me, ct);
                return Applied(task.Version + 1, id);

            case SyncAction.Complete:
                // Виконання перемагає: справу вже виконав хтось інший — операція застосована.
                if (task.Status != TaskState.Done)
                {
                    await TaskEndpoints.Complete(id, db, me, time, ct);
                }

                return Applied(await db.Tasks.Where(t => t.Id == id).Select(t => t.Version).SingleAsync(ct), id);

            case SyncAction.Update:
                var server = JsonSerializer.SerializeToNode(TaskResponse.From(task, time.GetUtcNow()), json)!.AsObject();
                var apply = new JsonObject();
                var conflicts = new List<string>();
                foreach (var (field, value) in fields)
                {
                    var serverValue = server[field] ?? (field is "due_date" or "due_time" ? server["due_at"] : null);
                    switch (SyncMerge.Decide(TaskFields[field], history.Changed.Contains(field), value, serverValue))
                    {
                        case SyncDecision.Apply:
                            apply[field] = value?.DeepClone();
                            break;
                        case SyncDecision.Conflict:
                            conflicts.Add(field);
                            break;
                    }
                }

                if (apply.Count > 0)
                {
                    await TaskEndpoints.Update(id, apply.Deserialize<TaskRequest>(json)!, db, me, time, ct);
                    db.ChangeTracker.Clear();
                }

                if (conflicts.Count > 0)
                {
                    var current = await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id, ct);
                    return await ConflictAsync(db, me, time, current, SyncConflictKind.FieldConflict, conflicts, history, fields, json, ct);
                }

                return Applied(await db.Tasks.Where(t => t.Id == id).Select(t => t.Version).SingleAsync(ct), id);

            default:
                throw LocationAccess.Invalid("action", "required");
        }
    }

    private sealed record History(HashSet<string> Changed, Dictionary<string, JsonNode?> BaseValues);

    /// <summary>
    /// Що змінилось на сервері після <paramref name="baseVersion"/> — з журналу змін. Якщо журнал неповний (очищено),
    /// вважаємо, що змінилось усе: для тексту й грошей це конфлікт, а не тихий перезапис.
    /// </summary>
    private static async Task<History> HistoryAsync(ModeSyncDbContext db, Guid id, long baseVersion, long currentVersion, CancellationToken ct)
    {
        var changes = await db.EntityChanges.AsNoTracking().Where(c => c.EntityId == id && c.Version > baseVersion)
            .OrderBy(c => c.Seq).Select(c => new { c.Version, c.Changes }).ToListAsync(ct);
        if (currentVersion > baseVersion && !changes.Any(c => c.Version == baseVersion + 1))
        {
            return new([.. TaskFields.Keys], []);
        }

        var changed = new HashSet<string>();
        var baseValues = new Dictionary<string, JsonNode?>();
        foreach (var change in changes.Where(c => c.Changes is not null))
        {
            foreach (var (column, value) in JsonNode.Parse(change.Changes!)!.AsObject())
            {
                // Колонки due_at / due_start / due_has_time — це поля терміну в запиті.
                foreach (var field in column is "due_at" or "due_start" or "due_has_time" ? ["due_preset", "due_date", "due_time"] : (string[])[column])
                {
                    changed.Add(field);
                    baseValues.TryAdd(field, value?["old"]?.DeepClone());
                }
            }
        }

        return new(changed, baseValues);
    }

    private static async Task<SyncOp> ConflictAsync(
        ModeSyncDbContext db, CurrentUser me, TimeProvider time, TaskItem task, SyncConflictKind kind, List<string> fields, History history,
        JsonObject client, JsonSerializerOptions json, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var server = JsonSerializer.SerializeToNode(TaskResponse.From(task, now), json)!.AsObject();
        var conflict = new SyncConflict
        {
            EntityType = "task",
            EntityId = task.Id,
            LocationId = task.LocationId,
            UserId = me.UserId!.Value,
            Kind = kind,
            Fields = fields,
            BaseValues = new JsonObject(fields.Select(f => KeyValuePair.Create(f, history.BaseValues.GetValueOrDefault(f)?.DeepClone()))).ToJsonString(),
            ServerValues = new JsonObject(fields.Select(f => KeyValuePair.Create(f, server[f]?.DeepClone()))).ToJsonString(),
            ClientValues = client.ToJsonString(),
            Status = SyncConflictStatus.Open,
            CreatedAt = now,
            ExpiresAt = now + SyncConflict.Lifetime,
        };
        db.SyncConflicts.Add(conflict);
        await db.SaveChangesAsync(ct);
        return new SyncOp { Status = SyncOpStatus.Conflict, EntityId = task.Id, Version = task.Version, ConflictId = conflict.Id };
    }

    private static SyncOp Applied(long version, Guid id) => new() { Status = SyncOpStatus.Applied, EntityId = id, Version = version };

    private static SyncOpResult Result(SyncOp o) => new(o.OpId, o.Status, o.EntityId, o.Version, o.ConflictId, o.ErrorCode);

    /// <summary>
    /// Зміни після курсора з локацій користувача; справи з обмеженою видимістю — лише видимі йому.
    /// Курсор старший за журнал (90 днів) — <c>resync_required</c>: повна пересинхронізація.
    /// </summary>
    private static async Task<SyncChangesResponse> Changes(long? since, int? limit, ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var cursor = since ?? 0;
        var take = Math.Clamp(limit ?? 500, 1, 1000);
        var userId = me.UserId!.Value;
        var locations = me.LocationIds.ToList();
        var oldest = await db.EntityChanges.MinAsync(c => (long?)c.Seq, ct);
        if (cursor > 0 && oldest is { } first && cursor < first - 1)
        {
            return new([], await db.EntityChanges.MaxAsync(c => c.Seq, ct), false, true);
        }

        var page = await db.EntityChanges.AsNoTracking()
            .Where(c => c.Seq > cursor && ((c.LocationId != null && locations.Contains(c.LocationId.Value)) || c.RelatedUserId == userId))
            .OrderBy(c => c.Seq).Take(take + 1).ToListAsync(ct);
        var more = page.Count > take;
        page = [.. page.Take(take)];
        var restricted = page.Where(c => c.Restricted).Select(c => c.EntityId).Distinct().ToList();
        var visible = restricted.Count == 0 ? []
            : (await db.Tasks.IgnoreQueryFilters().Where(t => restricted.Contains(t.Id)).Where(TaskEndpoints.VisibleTo(userId)).Select(t => t.Id).ToListAsync(ct)).ToHashSet();
        var next = page.Count > 0 ? page[^1].Seq : Math.Max(cursor, await db.EntityChanges.MaxAsync(c => (long?)c.Seq, ct) ?? 0);
        return new([.. page.Where(c => !c.Restricted || visible.Contains(c.EntityId)).Select(ChangeMessage.From)], next, more, false);
    }

    /// <summary>Свої відкриті конфлікти, а для Редактора й Власника — ще й конфлікти їхніх локацій.</summary>
    private static async Task<List<SyncConflictResponse>> Conflicts(ModeSyncDbContext db, CurrentUser me, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var editing = await db.LocationMembers.Where(m => m.UserId == userId && m.Role >= LocationRole.Editor).Select(m => m.LocationId).ToListAsync(ct);
        var conflicts = await db.SyncConflicts.AsNoTracking()
            .Where(c => c.Status == SyncConflictStatus.Open && (c.UserId == userId || (c.LocationId != null && editing.Contains(c.LocationId.Value))))
            .OrderByDescending(c => c.CreatedAt).ToListAsync(ct);
        return [.. conflicts.Select(From)];
    }

    /// <summary>
    /// Вирішити: лишити поточну, застосувати свою чи об'єднане вручну. Може автор офлайн-зміни або Редактор / Власник локації.
    /// </summary>
    private static async Task<SyncConflictResponse> Resolve(
        Guid id, ResolveConflictRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, IOptions<JsonOptions> json, CancellationToken ct)
    {
        var conflict = await db.SyncConflicts.SingleOrDefaultAsync(c => c.Id == id && c.Status == SyncConflictStatus.Open, ct)
            ?? throw new AppException(ErrorKind.NotFound, "sync_conflict_not_found");
        if (conflict.UserId != me.UserId)
        {
            await LocationAccess.RequireAsync(db, me, conflict.LocationId ?? Guid.Empty, LocationRole.Editor, ct);
        }

        var resolution = request.Resolution ?? throw LocationAccess.Invalid("resolution", "required");
        var values = resolution switch
        {
            SyncResolution.KeepMine => JsonNode.Parse(conflict.ClientValues ?? "{}")!.AsObject(),
            SyncResolution.Merged => request.Values ?? throw LocationAccess.Invalid("values", "required"),
            _ => [],
        };

        if (conflict.EntityType == "task")
        {
            var task = await db.Tasks.IgnoreQueryFilters([ModeSyncDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == conflict.EntityId, ct);
            if (resolution != SyncResolution.KeepServer && task.DeletedAt is not null)
            {
                // «Відновити з вашими змінами».
                task.DeletedAt = null;
                await db.SaveChangesAsync(ct);
            }

            if (resolution != SyncResolution.KeepServer && conflict.Kind == SyncConflictKind.DeleteEdited)
            {
                await TaskEndpoints.Delete(task.Id, db, me, ct);
            }
            else if (values.Where(v => TaskFields.ContainsKey(v.Key)).ToList() is { Count: > 0 } fields)
            {
                var apply = new JsonObject(fields.Select(f => KeyValuePair.Create(f.Key, f.Value?.DeepClone())));
                await TaskEndpoints.Update(task.Id, apply.Deserialize<TaskRequest>(json.Value.SerializerOptions)!, db, me, time, ct);
            }
        }

        (conflict.Status, conflict.Resolution, conflict.ResolvedBy, conflict.ResolvedAt) = (SyncConflictStatus.Resolved, resolution, me.UserId, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return From(conflict);
    }

    private static SyncConflictResponse From(SyncConflict c) => new(
        c.Id, c.EntityType, c.EntityId, c.LocationId, c.UserId, c.Kind, c.Fields,
        Parse(c.BaseValues), Parse(c.ServerValues), Parse(c.ClientValues), c.Status, c.CreatedAt, c.ExpiresAt);

    private static JsonNode? Parse(string? json) => json is null ? null : JsonNode.Parse(json);
}
