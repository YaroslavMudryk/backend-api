using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Notifications;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>
/// Щохвилини: тихе data-повідомлення <c>{"type":"sync"}</c> на телефони учасників локацій, де за минулу хвилину щось змінилось,
/// щоб застосунок у фоні дотягнув зміни через <c>/sync/changes</c>. Вміст змін у push не передається.
/// Записи з обмеженою видимістю будять лише того, кого вони стосуються.
/// </summary>
/// <remarks>ponytail: шле й пристроям з відкритим SSE та автору зміни; не більше одного push на пристрій за хвилину — якщо стане шумно, пропускати сесії з живим SSE.</remarks>
public sealed class SyncPushJob(ModeSyncDbContext db, IPushSender push, TimeProvider time) : TrackedJob
{
    private static readonly Dictionary<string, string> Data = new() { ["type"] = "sync" };

    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var to = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
        var from = to.AddMinutes(-1);
        var changes = await db.EntityChanges.Where(c => c.CreatedAt >= from && c.CreatedAt < to)
            .Select(c => new { c.LocationId, c.RelatedUserId, c.Restricted }).Distinct().ToListAsync(cancellationToken);
        var locations = changes.Where(c => !c.Restricted && c.LocationId is not null).Select(c => c.LocationId!.Value).Distinct().ToList();
        var related = changes.Where(c => c.RelatedUserId is not null).Select(c => c.RelatedUserId!.Value).Distinct().ToList();
        if (locations.Count == 0 && related.Count == 0)
        {
            run.Summary = "no changes";
            return;
        }

        var users = await db.LocationMembers.Where(m => locations.Contains(m.LocationId)).Select(m => m.UserId)
            .Union(db.Users.Where(u => related.Contains(u.Id)).Select(u => u.Id)).ToListAsync(cancellationToken);
        var tokens = await db.DeviceTokens.Where(t => users.Contains(t.UserId) && t.Platform != DevicePlatform.Web).ToListAsync(cancellationToken);
        var sent = 0;
        foreach (var token in tokens)
        {
            var (result, _) = await push.SendAsync(new PushMessage(token.Token, token.Platform, null, null, Data, false, token.Sound, token.Vibrate), cancellationToken);
            if (result == PushResult.NotConfigured)
            {
                break;
            }

            if (result == PushResult.InvalidToken)
            {
                await db.DeviceTokens.Where(t => t.Id == token.Id).ExecuteDeleteAsync(cancellationToken);
            }

            sent += result == PushResult.Sent ? 1 : 0;
        }

        run.Metric("sync_pushes_sent", sent);
        run.Summary = $"{sent} silent pushes for {users.Count} users";
    }
}
