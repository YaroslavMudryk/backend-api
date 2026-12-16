using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Users;
using ModeSync.Jobs;

namespace ModeSync.Tests.Integration.Jobs;

public sealed class AccountCleanupTests(Containers containers)
{
    [Fact]
    public async Task Only_expired_refresh_tokens_are_deleted()
    {
        await using var node = await StartNodeAsync();
        var now = DateTimeOffset.UtcNow;
        var user = new User { Email = $"{Guid.NewGuid():N}@example.com" };
        var session = new UserSession { UserId = user.Id, CreatedAt = now, LastActiveAt = now };
        await node.DbAsync(db =>
        {
            db.Users.Add(user);
            db.UserSessions.Add(session);
            db.RefreshTokens.AddRange(
                new RefreshToken { SessionId = session.Id, TokenHash = "expired", CreatedAt = now.AddDays(-61), ExpiresAt = now.AddDays(-1), UsedAt = now.AddDays(-60) },
                new RefreshToken { SessionId = session.Id, TokenHash = "used-but-valid", CreatedAt = now.AddDays(-1), ExpiresAt = now.AddDays(59), UsedAt = now },
                new RefreshToken { SessionId = session.Id, TokenHash = "current", CreatedAt = now, ExpiresAt = now.AddDays(60) });
            return db.SaveChangesAsync();
        });

        await node.TriggerAsync(nameof(AccountCleanupJob));
        await node.WaitForRunsAsync(nameof(AccountCleanupJob));

        var left = await node.DbAsync(db => db.RefreshTokens.Where(t => t.SessionId == session.Id).Select(t => t.TokenHash).ToListAsync());
        Assert.Equal(["current", "used-but-valid"], left.Order());
    }

    [Fact]
    public async Task Ip_addresses_older_than_30_days_are_erased_but_location_stays()
    {
        await using var node = await StartNodeAsync();
        var now = DateTimeOffset.UtcNow;
        var ip = System.Net.IPAddress.Parse("203.0.113.7");
        var user = new User { Email = $"{Guid.NewGuid():N}@example.com" };
        var old = new UserSession { UserId = user.Id, CreatedAt = now.AddDays(-40), LastActiveAt = now, Ip = ip, IpUpdatedAt = now.AddDays(-31), IpCity = "Kyiv", IpCountry = "UA" };
        var recent = new UserSession { UserId = user.Id, CreatedAt = now, LastActiveAt = now, Ip = ip, IpUpdatedAt = now.AddDays(-29) };
        var oldEvent = new SecurityEvent { UserId = user.Id, Type = SecurityEventType.SignIn, Ip = ip, IpCity = "Kyiv", CreatedAt = now.AddDays(-31) };
        var recentEvent = new SecurityEvent { UserId = user.Id, Type = SecurityEventType.SignIn, Ip = ip, CreatedAt = now.AddDays(-1) };
        await node.DbAsync(db =>
        {
            db.Users.Add(user);
            db.UserSessions.AddRange(old, recent);
            db.SecurityEvents.AddRange(oldEvent, recentEvent);
            return db.SaveChangesAsync();
        });

        await node.TriggerAsync(nameof(AccountCleanupJob));
        await node.WaitForRunsAsync(nameof(AccountCleanupJob));

        var sessions = await node.DbAsync(db => db.UserSessions.Where(s => s.UserId == user.Id).ToDictionaryAsync(s => s.Id));
        var events = await node.DbAsync(db => db.SecurityEvents.Where(e => e.UserId == user.Id).ToDictionaryAsync(e => e.Id));
        Assert.Null(sessions[old.Id].Ip);
        Assert.Equal("Kyiv", sessions[old.Id].IpCity);
        Assert.Equal(ip, sessions[recent.Id].Ip);
        Assert.Null(events[oldEvent.Id].Ip);
        Assert.Equal("Kyiv", events[oldEvent.Id].IpCity);
        Assert.Equal(ip, events[recentEvent.Id].Ip);
    }

    [Fact]
    public async Task Security_events_older_than_180_days_are_deleted()
    {
        await using var node = await StartNodeAsync();
        var now = DateTimeOffset.UtcNow;
        var user = new User { Email = $"{Guid.NewGuid():N}@example.com" };
        var old = new SecurityEvent { UserId = user.Id, Type = SecurityEventType.SignIn, CreatedAt = now.AddDays(-181) };
        var kept = new SecurityEvent { UserId = user.Id, Type = SecurityEventType.SignIn, CreatedAt = now.AddDays(-179) };
        await node.DbAsync(db =>
        {
            db.Users.Add(user);
            db.SecurityEvents.AddRange(old, kept);
            return db.SaveChangesAsync();
        });

        await node.TriggerAsync(nameof(AccountCleanupJob));
        await node.WaitForRunsAsync(nameof(AccountCleanupJob));

        Assert.Equal([kept.Id], await node.DbAsync(db => db.SecurityEvents.Where(e => e.UserId == user.Id).Select(e => e.Id).ToListAsync()));
    }

    [Fact]
    public async Task Blocks_with_a_passed_date_are_lifted_and_permanent_ones_stay()
    {
        await using var node = await StartNodeAsync();
        var now = DateTimeOffset.UtcNow;
        var expired = new User { Email = $"{Guid.NewGuid():N}@example.com", Status = UserStatus.Blocked, BlockedReason = "spam", BlockedUntil = now.AddMinutes(-1) };
        var permanent = new User { Email = $"{Guid.NewGuid():N}@example.com", Status = UserStatus.Blocked, BlockedReason = "fraud" };
        await node.DbAsync(db =>
        {
            db.Users.AddRange(expired, permanent);
            return db.SaveChangesAsync();
        });

        await node.TriggerAsync(nameof(UnblockAccountsJob));
        await node.WaitForRunsAsync(nameof(UnblockAccountsJob));

        var users = await node.DbAsync(db => db.Users.Where(u => u.Id == expired.Id || u.Id == permanent.Id).ToDictionaryAsync(u => u.Id));
        Assert.Equal(UserStatus.Active, users[expired.Id].Status);
        Assert.Null(users[expired.Id].BlockedReason);
        Assert.Equal(UserStatus.Blocked, users[permanent.Id].Status);
        var evt = await node.DbAsync(db => db.SecurityEvents.SingleAsync(e => e.UserId == expired.Id));
        Assert.Equal((SecurityEventType.AccountUnblocked, SecurityActor.System), (evt.Type, evt.Actor));
    }

    private Task<JobNode> StartNodeAsync() => JobNode.StartAsync(containers, "account_cleanup_" + Guid.NewGuid().ToString("N")[..12]);
}
