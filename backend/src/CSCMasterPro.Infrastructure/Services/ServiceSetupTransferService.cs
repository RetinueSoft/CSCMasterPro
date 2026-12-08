using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Services;

/// Copies the service setup (on/off, checked, questions, documents) from one database to
/// another: `export-services` on the shop PC, `import-services` on the server
/// (docs/deploy-vps.md). Nothing else is in the file.
public class ServiceSetupTransferService(CscDbContext db, ServiceContentService content)
{
    public async Task<ServiceSetupFile> ExportAsync(CancellationToken ct)
    {
        var settings = await db.ServiceSettings.AsNoTracking().ToDictionaryAsync(s => s.ServiceKey, ct);
        var services = new List<ServiceSetupEntry>();
        foreach (var service in ServiceCatalog.All)
        {
            var (questions, documents) = await content.LoadAsync(service.Key, ct);
            var setting = settings.GetValueOrDefault(service.Key);
            services.Add(new ServiceSetupEntry(service.Key, service.Code, setting?.IsActive ?? false,
                setting?.IsVerified ?? false, questions, documents));
        }
        return new ServiceSetupFile(ServiceSetupFile.FormatName, ServiceSetupFile.CurrentVersion, DateTimeOffset.UtcNow, services);
    }

    /// The import of a setup command on the server: recorded as done by the first admin,
    /// so the server needs its admin login (create-admin) first.
    public async Task<OperationResult<ServiceSetupImportResult>> ImportAsFirstAdminAsync(ServiceSetupFile file, CancellationToken ct)
    {
        var admin = await db.Users.Where(u => u.Role == UserRole.Admin && u.IsActive)
            .OrderBy(u => u.CreatedAt).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        return admin is null
            ? OperationResult<ServiceSetupImportResult>.Invalid("Create the admin login first (create-admin).")
            : await ImportAsync(file, admin.Value, ct);
    }

    /// Replaces the setup of every service in the file (services not in it are left alone).
    /// Every service is checked first with the editor's rules; on any error nothing changes.
    public async Task<OperationResult<ServiceSetupImportResult>> ImportAsync(ServiceSetupFile file, Guid userId, CancellationToken ct)
    {
        if (file.Format != ServiceSetupFile.FormatName || file.Version != ServiceSetupFile.CurrentVersion)
            return OperationResult<ServiceSetupImportResult>.Invalid("This is not a CSCMasterPro service setup file (export-services).");

        var errors = new Dictionary<string, string>();
        var accepted = new List<(ServiceDefinition Service, ServiceSetupEntry Entry, ServiceContentRules.Result Rules)>();
        foreach (var entry in file.Services ?? [])
        {
            var service = ServiceCatalog.Find(entry.Key);
            if (service is null) { errors[entry.Key] = "Unknown service: this server's version does not have it."; continue; }
            if (accepted.Any(a => a.Service.Key == entry.Key)) { errors[entry.Key] = "Listed twice."; continue; }
            var rules = ServiceContentRules.Normalize(entry.Questions ?? [], entry.Documents ?? []);
            foreach (var (field, message) in rules.Errors) errors[$"{service.Code}.{field}"] = message;
            accepted.Add((service, entry, rules));
        }
        if (errors.Count > 0) return OperationResult<ServiceSetupImportResult>.Invalid(errors);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var keys = accepted.Select(a => a.Service.Key).ToList();
        db.ServiceQuestions.RemoveRange(await db.ServiceQuestions.Where(q => keys.Contains(q.ServiceKey)).ToListAsync(ct));
        db.ServiceDocuments.RemoveRange(await db.ServiceDocuments.Where(d => keys.Contains(d.ServiceKey)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);

        var settings = await db.ServiceSettings.Where(s => keys.Contains(s.ServiceKey)).ToDictionaryAsync(s => s.ServiceKey, ct);
        foreach (var (service, entry, rules) in accepted)
        {
            content.AddRows(service.Key, rules.Questions, rules.Documents);
            if (!settings.TryGetValue(service.Key, out var setting))
                db.ServiceSettings.Add(setting = new ServiceSetting { ServiceKey = service.Key });
            setting.IsActive = entry.IsActive;
            setting.IsVerified = entry.Verified;
            setting.ContentSeeded = true;
            setting.UpdatedAt = DateTimeOffset.UtcNow;
            setting.UpdatedBy = userId;
        }
        var active = accepted.Where(a => a.Entry.IsActive).Select(a => a.Service.Code).ToList();
        db.Audit(userId, AuditActions.ServiceSetupImported,
            note: $"{accepted.Count} service(s) from a file exported {file.ExportedAt:yyyy-MM-dd HH:mm}; on: {(active.Count > 0 ? string.Join(", ", active) : "none")}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return OperationResult<ServiceSetupImportResult>.Success(new ServiceSetupImportResult(accepted.Count, active.Count, active));
    }
}
