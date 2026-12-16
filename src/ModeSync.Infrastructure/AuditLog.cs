using System.Text.Json;
using ModeSync.Application;
using ModeSync.Domain.Admin;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Infrastructure;

internal sealed class AuditLog(ModeSyncDbContext db, CurrentUser currentUser, TimeProvider time) : IAuditLog
{
    public void Record(string action, object? before, object? after, string? reason = null, Guid? targetUserId = null, string? targetRef = null)
    {
        db.AdminAuditLogs.Add(new AdminAuditLog
        {
            AdminId = currentUser.UserId ?? throw new InvalidOperationException("Audit record requires an authenticated admin."),
            Action = action,
            TargetUserId = targetUserId,
            TargetRef = targetRef,
            Before = Json(before),
            After = Json(after),
            Reason = reason,
            CreatedAt = time.GetUtcNow(),
        });
    }

    private static string? Json(object? value) => value is null ? null : JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
}
