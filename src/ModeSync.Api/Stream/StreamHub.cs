using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using ModeSync.Infrastructure.Persistence;
using StackExchange.Redis;

namespace ModeSync.Api.Stream;

public sealed class StreamOptions
{
    public int MaxConnectionsPerUser { get; set; } = 5;

    public int HeartbeatSeconds { get; set; } = 15;

    /// <summary>Скільки подій можна дотягнути з <c>Last-Event-ID</c>; давніше — <c>resync</c> через <c>/sync/changes</c>.</summary>
    public int ReplayMinutes { get; set; } = 5;
}

/// <summary>Одне SSE-з'єднання: локації користувача (оновлюються при зміні членства) і черга подій до відправлення.</summary>
public sealed class StreamConnection(Guid userId, Guid? sessionId = null)
{
    public Guid Id { get; } = Guid.CreateVersion7();

    public Guid UserId { get; } = userId;

    public Guid? SessionId { get; } = sessionId;

    public HashSet<Guid> Locations { get; set; } = [];

    public Channel<ChangeMessage> Queue { get; } = Channel.CreateBounded<ChangeMessage>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    /// <summary>Зміна системних банерів: бачать усі.</summary>
    public const string BannersType = "banners";

    /// <summary>Сповіщення (<c>notification</c>) адресоване конкретному пристрою — лише його з'єднанням.</summary>
    public bool Sees(ChangeMessage m) => m.Type == BannersType || (m.Type == "notification"
        ? m.RelatedUserId == UserId && (m.SessionId is null || m.SessionId == SessionId)
        : (m.LocationId is { } l && Locations.Contains(l)) || m.RelatedUserId == UserId);
}

/// <summary>
/// Розсилка подій на цьому вузлі: підписка на <c>loc:*:events</c> у Redis, фільтр за локаціями з'єднання
/// і, для справ з обмеженою видимістю, перевірка прав у БД перед доставкою.
/// </summary>
public sealed class StreamHub(IConnectionMultiplexer redis, IServiceScopeFactory scopes) : IHostedService, IDisposable
{
    private readonly ConcurrentDictionary<Guid, StreamConnection> connections = new();
    private readonly CancellationTokenSource stopping = new();
    private ChannelMessageQueue? subscription;
    private Task listening = Task.CompletedTask;
    private int stopped;

    public int Count => connections.Count;

    public void Dispose() => stopping.Dispose();

    /// <summary>Підписка у фоні з повторами: недоступний Redis не заважає API стартувати (готовність покаже health check).</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        listening = Task.Run(() => SubscribeAsync(stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>Хост може зупиняти службу більше одного разу; <see cref="stopping"/> звільняє лише <see cref="Dispose"/>.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref stopped, 1) == 1)
        {
            return;
        }

        await stopping.CancelAsync();
        if (subscription is not null)
        {
            await subscription.UnsubscribeAsync();
        }

        await listening.ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private async Task SubscribeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                subscription = await redis.GetSubscriber().SubscribeAsync(ChangeMessage.AllChannels);
                // Послідовна обробка: події однієї локації доходять у порядку seq.
                subscription.OnMessage(async message =>
                {
                    if (JsonSerializer.Deserialize<ChangeMessage>(message.Message.ToString(), ChangeJournalInterceptor.Json) is { } change)
                    {
                        await DispatchAsync(change, CancellationToken.None);
                    }
                });
                return;
            }
            catch (RedisException)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    public async Task<StreamConnection> OpenAsync(Guid userId, CancellationToken ct, Guid? sessionId = null)
    {
        var connection = new StreamConnection(userId, sessionId) { Locations = await LocationsAsync(userId, ct) };
        connections[connection.Id] = connection;
        return connection;
    }

    public void Close(StreamConnection connection) => connections.TryRemove(connection.Id, out _);

    /// <summary>Подія — тим з'єднанням, що бачать її локацію й сам запис.</summary>
    public async Task DispatchAsync(ChangeMessage change, CancellationToken ct)
    {
        if (change.EntityType == "location_member" && change.RelatedUserId is { } member)
        {
            foreach (var c in connections.Values.Where(c => c.UserId == member))
            {
                c.Locations = await LocationsAsync(member, ct);
            }
        }

        var visible = new Dictionary<Guid, bool>();
        foreach (var c in connections.Values.Where(c => c.Sees(change)))
        {
            if (change.Restricted)
            {
                if (!visible.TryGetValue(c.UserId, out var sees))
                {
                    visible[c.UserId] = sees = await VisibleAsync(c.UserId, change, ct);
                }

                if (!sees)
                {
                    continue;
                }
            }

            c.Queue.Writer.TryWrite(change);
        }
    }

    /// <summary>Права на запис з обмеженою видимістю — на момент доставки (зокрема для видаленого).</summary>
    public async Task<bool> VisibleAsync(Guid userId, ChangeMessage change, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        return (await RestrictedChanges.VisibleAsync(db, userId, [(change.EntityType, change.EntityId)], ct)).Contains(change.EntityId);
    }

    private async Task<HashSet<Guid>> LocationsAsync(Guid userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ModeSyncDbContext>();
        return [.. await db.LocationMembers.Where(m => m.UserId == userId).Select(m => m.LocationId).ToListAsync(ct)];
    }
}
