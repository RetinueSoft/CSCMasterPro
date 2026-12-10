using CSCMasterPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CSCMasterPro.Infrastructure.Storage;

/// Deletes ID images whose retention has passed: unsaved scans after a day, attached
/// documents after Storage:RetentionDays. Runs at start and then every hour.
public class RetentionWorker(IServiceScopeFactory scopes, ILogger<RetentionWorker> logger) : BackgroundService
{
    public static readonly Guid SystemUserId = Guid.Empty;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var deleted = await DeleteExpiredAsync(
                    scope.ServiceProvider.GetRequiredService<CscDbContext>(),
                    scope.ServiceProvider.GetRequiredService<SecureStore>(),
                    DateTimeOffset.UtcNow, stoppingToken);
                if (deleted > 0) logger.LogInformation("Retention: deleted {Count} expired document(s).", deleted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Retention run failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public static async Task<int> DeleteExpiredAsync(CscDbContext db, SecureStore store, DateTimeOffset now, CancellationToken ct)
    {
        // DateTimeOffset comparisons are filtered in memory after a coarse query, so the
        // same code runs on PostgreSQL and on SQLite (tests).
        var candidates = await db.CustomerDocuments.Where(d => d.DeleteAfter != null).ToListAsync(ct);
        var expired = candidates.Where(d => d.DeleteAfter < now).ToList();
        foreach (var doc in expired)
        {
            store.DeleteFile(doc.StoredFileName);
            // The full picture is on a shop PC: only this copy goes; the record (path, details) stays.
            if (doc.LocalPath is not null) (doc.StoredFileName, doc.DeleteAfter) = ("", null);
            else db.CustomerDocuments.Remove(doc);
            db.Audit(SystemUserId, AuditActions.DocumentExpired, doc.CustomerId, doc.Id);
        }
        await db.SaveChangesAsync(ct);
        return expired.Count;
    }
}
