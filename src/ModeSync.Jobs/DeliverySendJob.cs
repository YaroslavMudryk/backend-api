using Microsoft.Extensions.Configuration;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Jobs;

/// <summary>Кожні 10 с: доставки сповіщень у push, email і in-app.</summary>
public sealed class DeliverySendJob(ModeSyncDbContext db, IPushSender push, IEmailSender email, IConnectionMultiplexer redis, TimeProvider time, IConfiguration config) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        // Посилання відписки лише коли відомо публічну адресу API (App:ApiUrl, у продакшні https://api.<домен>).
        var (baseUrl, secret) = (config["App:ApiUrl"]?.TrimEnd('/'), config["Auth:Jwt:SigningKey"]);
        Func<Guid, string, string>? unsubscribe = string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(secret)
            ? null
            : (user, type) => $"{baseUrl}/unsubscribe/{UnsubscribeToken.Create(secret, user, type)}";
        var sent = await DeliverySender.RunAsync(db, push, email, redis, time.GetUtcNow(), cancellationToken, unsubscribe);
        run.Metric("notifications_sent", sent);
        run.Summary = $"{sent} deliveries sent";
    }
}
