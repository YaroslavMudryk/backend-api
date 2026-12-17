using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ModeSync.Api.Auth;
using ModeSync.Api.Locations;
using ModeSync.Application;
using ModeSync.Domain.Locations;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Tasks;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Profile;

public sealed record ExportRequest(ExportFormat Format = ExportFormat.Json);

public sealed record DataExportResponse(
    Guid Id, ExportFormat Format, DataExportStatus Status, long? SizeBytes, DateTimeOffset CreatedAt, DateTimeOffset? ReadyAt, DateTimeOffset? ExpiresAt);

/// <param name="NewOwnerId"><c>null</c> — інших учасників немає, локацію буде видалено.</param>
public sealed record DeletionLocation(Guid Id, string Name, Guid? NewOwnerId, string? NewOwnerName);

/// <summary>Що станеться з локаціями, де я власник; решту я просто покину.</summary>
public sealed record DeletionPreview(IReadOnlyList<DeletionLocation> Transferred, IReadOnlyList<DeletionLocation> Deleted, int LeftLocations);

/// <param name="ConfirmEmail">Email акаунта — підтвердження, що видаляється саме він.</param>
public sealed record DeleteAccountRequest(string? ConfirmEmail);

/// <summary>Експорт усіх даних (архів 7 днів, лише власнику) і видалення акаунта з передачею локацій.</summary>
public static class AccountEndpoints
{
    public static void MapAccountEndpoints(this RouteGroupBuilder api)
    {
        var me = api.MapGroup("/me").WithTags("Account");
        me.MapPost("/export", Export).RequireRateLimiting("export");
        me.MapGet("/exports", async (ModeSyncDbContext db, CurrentUser user, CancellationToken ct) =>
            await db.DataExports.Where(e => e.UserId == user.UserId).OrderByDescending(e => e.CreatedAt).Take(20)
                .Select(e => new DataExportResponse(e.Id, e.Format, e.Status, e.SizeBytes, e.CreatedAt, e.ReadyAt, e.ExpiresAt)).ToListAsync(ct));
        me.MapGet("/exports/{id:guid}/download", Download);
        me.MapGet("/deletion-preview", (ModeSyncDbContext db, CurrentUser user, CancellationToken ct) => PreviewAsync(db, user.UserId!.Value, ct));
        me.MapDelete("", Delete);
    }

    private static async Task<IResult> Export(
        ExportRequest? request, ModeSyncDbContext db, CurrentUser me, SecurityJournal journal, TimeProvider time, CancellationToken ct)
    {
        var export = new DataExport { UserId = me.UserId!.Value, Format = request?.Format ?? ExportFormat.Json, Status = DataExportStatus.Queued, CreatedAt = time.GetUtcNow() };
        db.DataExports.Add(export);
        journal.Record(export.UserId, SecurityEventType.DataExported, me.SessionId, new { export.Id, export.Format });
        await db.SaveChangesAsync(ct);
        return Results.Accepted($"/me/exports/{export.Id}", new DataExportResponse(export.Id, export.Format, export.Status, null, export.CreatedAt, null, null));
    }

    /// <summary>Лише власник; після 7 днів — <c>410 export_expired</c>.</summary>
    private static async Task<IResult> Download(Guid id, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var export = await db.DataExports.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id && e.UserId == me.UserId, ct)
            ?? throw new AppException(ErrorKind.NotFound, "export_not_found");
        if (export.Status == DataExportStatus.Expired || (export.ExpiresAt is { } until && until <= time.GetUtcNow()))
        {
            throw new AppException(ErrorKind.Gone, "export_expired");
        }

        return export is { Status: DataExportStatus.Ready, Archive: { } archive }
            ? Results.File(archive, "application/zip", $"modesync-export-{export.CreatedAt:yyyy-MM-dd}.zip")
            : throw new AppException(ErrorKind.Conflict, "export_not_ready");
    }

    private static async Task<DeletionPreview> PreviewAsync(ModeSyncDbContext db, Guid userId, CancellationToken ct)
    {
        var mine = await db.LocationMembers.Where(m => m.UserId == userId).Select(m => new { m.LocationId, m.Location.Name, m.Role }).ToListAsync(ct);
        var owned = mine.Where(m => m.Role == LocationRole.Owner).Select(m => m.LocationId).ToList();
        var others = await db.LocationMembers.Where(m => owned.Contains(m.LocationId) && m.UserId != userId)
            .Select(m => new { Member = m, Name = db.Users.Where(u => u.Id == m.UserId).Select(u => u.DisplayName ?? u.Email).Single() }).ToListAsync(ct);
        var result = mine.Where(m => m.Role == LocationRole.Owner).Select(m =>
        {
            var next = LocationOwnership.NextOwner(others.Where(o => o.Member.LocationId == m.LocationId).Select(o => o.Member));
            return new DeletionLocation(m.LocationId, m.Name, next?.UserId, next is null ? null : others.First(o => o.Member == next).Name);
        }).ToList();
        return new([.. result.Where(r => r.NewOwnerId is not null)], [.. result.Where(r => r.NewOwnerId is null)], mine.Count - owned.Count);
    }

    /// <summary>
    /// Передає локації (найвища роль, за рівності — хто раніше приєднався; новий власник отримує сповіщення), локації без
    /// інших учасників видаляє, стирає особисті дані й знеособлює акаунт. Спільні записи інших учасників лишаються.
    /// </summary>
    private static async Task<IResult> Delete(
        [FromBody] DeleteAccountRequest request, ModeSyncDbContext db, CurrentUser me, TimeProvider time, CancellationToken ct)
    {
        var userId = me.UserId!.Value;
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        if (!string.Equals(request.ConfirmEmail?.Trim(), user.Email, StringComparison.OrdinalIgnoreCase))
        {
            throw LocationAccess.Invalid("confirm_email", "mismatch");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('system_role'))", ct);
        if (user.SystemRole == SystemRole.Admin && await db.Users.CountAsync(u => u.SystemRole == SystemRole.Admin && u.Status != UserStatus.Deleted, ct) == 1)
        {
            throw new AppException(ErrorKind.Conflict, "last_admin");
        }

        var now = time.GetUtcNow();
        var preview = await PreviewAsync(db, userId, ct);
        var memberships = await db.LocationMembers.IgnoreQueryFilters().Where(m => m.UserId == userId).ToListAsync(ct);
        foreach (var t in preview.Transferred)
        {
            var next = await db.LocationMembers.SingleAsync(m => m.LocationId == t.Id && m.UserId == t.NewOwnerId, ct);
            next.Role = LocationRole.Owner;
        }

        foreach (var d in preview.Deleted)
        {
            db.Locations.Remove(await db.Locations.SingleAsync(l => l.Id == d.Id, ct));
        }

        db.LocationMembers.RemoveRange(memberships);
        await db.SaveChangesAsync(ct);

        // Особисте: входи, пристрої, сповіщення, налаштування, приватні справи, власні фінанси й календар.
        await db.RefreshTokens.Where(t => t.Session.UserId == userId).ExecuteDeleteAsync(ct);
        await db.DeviceTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(ct);
        await db.NotificationDeliveries.Where(d => d.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Notifications.Where(n => n.UserId == userId).ExecuteDeleteAsync(ct);
        await db.NotificationPreferences.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
        await db.UserNotificationSettings.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await db.NotificationPresets.Where(p => p.OwnerUserId == userId).ExecuteDeleteAsync(ct);
        await db.SystemBannerDismissals.Where(d => d.UserId == userId).ExecuteDeleteAsync(ct);
        await db.SeenMarkers.Where(s => s.UserId == userId).ExecuteDeleteAsync(ct);
        await db.MemberAliases.IgnoreQueryFilters().Where(a => a.OwnerUserId == userId).ExecuteDeleteAsync(ct);
        await db.GoogleCalendarLinks.Where(l => l.UserId == userId).ExecuteDeleteAsync(ct);
        await db.GoogleCalendarConnections.Where(c => c.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Reminders.IgnoreQueryFilters().Where(r => r.UserId == userId).ExecuteDeleteAsync(ct);
        await db.Events.IgnoreQueryFilters().Where(e => e.UserId == userId && e.LocationId == null).ExecuteDeleteAsync(ct);
        await db.Tasks.IgnoreQueryFilters().Where(t => t.CreatedBy == userId && t.Visibility == TaskVisibility.Private).ExecuteDeleteAsync(ct);
        // Особисті гроші: борги з людьми без акаунта, витрати поза локаціями, власні бюджети, мітки й категорії.
        // Борг із зареєстрованою людиною лишається — це і її запис; разом із ним лишається контакт.
        await db.Debts.IgnoreQueryFilters()
            .Where(d => d.UserId == userId && !db.Contacts.Any(c => c.Id == d.ContactId && c.LinkedUserId != null && c.LinkedUserId != userId))
            .ExecuteDeleteAsync(ct);
        await db.Contacts.IgnoreQueryFilters().Where(c => c.UserId == userId && !db.Debts.IgnoreQueryFilters().Any(d => d.ContactId == c.Id)).ExecuteDeleteAsync(ct);
        await db.Expenses.IgnoreQueryFilters().Where(e => e.UserId == userId && e.LocationId == null).ExecuteDeleteAsync(ct);
        await db.ExpenseBudgets.Where(b => b.UserId == userId && b.LocationId == null).ExecuteDeleteAsync(ct);
        await db.Tags.Where(t => t.UserId == userId && t.LocationId == null).ExecuteDeleteAsync(ct);
        await db.ExpenseCategories
            .Where(c => c.UserId == userId && c.LocationId == null
                && !db.Expenses.IgnoreQueryFilters().Any(e => e.CategoryId == c.Id) && !db.ExpenseCategories.Any(child => child.ParentId == c.Id))
            .ExecuteDeleteAsync(ct);
        await db.DataExports.Where(e => e.UserId == userId).ExecuteDeleteAsync(ct);
        await db.UserIdentities.Where(i => i.UserId == userId).ExecuteDeleteAsync(ct);
        await db.AccountRecoveryLinks.Where(l => l.UserId == userId && l.UsedAt == null).ExecuteDeleteAsync(ct);
        await db.UserSessions.Where(s => s.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.Ip, (System.Net.IPAddress?)null), ct);

        user.Email = $"deleted-{user.Id:N}@deleted.invalid";
        (user.DisplayName, user.AvatarUrl, user.Username, user.DiscoverableByUsername) = (null, null, null, false);
        (user.Status, user.ActiveLocationId, user.ActiveZoneId, user.BlockedReason) = (UserStatus.Deleted, null, null, null);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var t in preview.Transferred)
        {
            await Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.OwnershipReceived, "@location.ownership_received", null, "location", t.Id, Args: [t.Name]),
                [new Recipient(t.NewOwnerId!.Value, t.Id)], now, ct);
        }

        return Results.NoContent();
    }
}
