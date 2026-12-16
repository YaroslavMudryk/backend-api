using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Jobs;

/// <summary>Кожні 10 с: доставки сповіщень у push, email і in-app.</summary>
public sealed class DeliverySendJob(ModeSyncDbContext db, IPushSender push, IEmailSender email, IConnectionMultiplexer redis, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var sent = await DeliverySender.RunAsync(db, push, email, redis, time.GetUtcNow(), cancellationToken);
        run.Metric("notifications_sent", sent);
        run.Summary = $"{sent} deliveries sent";
    }
}
