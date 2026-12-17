using Microsoft.EntityFrameworkCore;
using ModeSync.Application;
using ModeSync.Domain.Notifications;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Notifications;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Jobs;

/// <summary>Щохвилини: збирає замовлені архіви, сповіщає власника, стирає прострочені.</summary>
public sealed class DataExportJob(ModeSyncDbContext db, IDataExportBuilder builder, TimeProvider time) : TrackedJob
{
    protected override async Task RunAsync(JobRunContext run, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var expired = await db.DataExports.Where(e => e.Status == DataExportStatus.Ready && e.ExpiresAt <= now)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, DataExportStatus.Expired).SetProperty(e => e.Archive, (byte[]?)null), cancellationToken);
        var queued = await db.DataExports.Where(e => e.Status == DataExportStatus.Queued).OrderBy(e => e.CreatedAt).Select(e => new { e.Id, e.UserId, e.Format }).Take(20)
            .ToListAsync(cancellationToken);
        var ready = 0;
        foreach (var export in queued)
        {
            // Кілька вузлів: архів збирає той, хто перший перевів його в RUNNING.
            if (await db.DataExports.Where(e => e.Id == export.Id && e.Status == DataExportStatus.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, DataExportStatus.Running), cancellationToken) == 0)
            {
                continue;
            }

            try
            {
                var archive = await builder.BuildAsync(export.UserId, export.Format == ExportFormat.CsvZip, cancellationToken);
                var at = time.GetUtcNow();
                await db.DataExports.Where(e => e.Id == export.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(e => e.Status, DataExportStatus.Ready).SetProperty(e => e.Archive, archive).SetProperty(e => e.SizeBytes, archive.Length)
                    .SetProperty(e => e.ReadyAt, at).SetProperty(e => e.ExpiresAt, at + DataExport.Lifetime), cancellationToken);
                await Notifier.PublishAsync(db, new NotificationDraft(NotificationCatalog.ExportReady, "@export.ready.title", "@export.ready.body", "data_export", export.Id),
                    [new Recipient(export.UserId)], at, cancellationToken);
                ready++;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                run.Warn($"export {export.Id}: {e.Message}");
                run.ItemFailed();
                await db.DataExports.Where(x => x.Id == export.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, DataExportStatus.Failed).SetProperty(x => x.Error, e.Message.Length > 1000 ? e.Message[..1000] : e.Message), cancellationToken);
            }
        }

        run.Metric("exports_ready", ready);
        run.Metric("exports_expired", expired);
        run.Summary = $"{ready} ready, {expired} expired";
    }
}
