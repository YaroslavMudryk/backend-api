using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Users;
using ModeSync.Jobs;

namespace ModeSync.Tests.Integration.Jobs;

public sealed class AccountCleanupTests(Containers containers)
{
    [Fact]
    public async Task Only_expired_refresh_tokens_are_deleted()
    {
        await using var node = await JobNode.StartAsync(containers, "account_cleanup");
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
}
