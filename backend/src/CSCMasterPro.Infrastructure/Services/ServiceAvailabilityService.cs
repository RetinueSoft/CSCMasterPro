using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Services;

/// Which services are switched on. Every service starts inactive (no row = inactive);
/// the admin turns them on from the Config page (to become a super-admin permission
/// later). The dashboard and the application flow see only active services.
public class ServiceAvailabilityService(CscDbContext db, ServiceContentService content)
{
    /// Dashboard: active services, in the shop's priority order.
    public async Task<IReadOnlyList<ServiceSummary>> ListActiveAsync(CancellationToken ct) =>
        await content.SummariesAsync(await ActiveKeysAsync(ct), ct);

    /// Config page: every service with its switch.
    public async Task<IReadOnlyList<ServiceActivation>> ListAllAsync(CancellationToken ct)
    {
        var settings = await db.ServiceSettings.AsNoTracking().ToDictionaryAsync(s => s.ServiceKey, ct);
        var questions = await db.ServiceQuestions.GroupBy(q => q.ServiceKey).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var documents = await db.ServiceDocuments.GroupBy(d => d.ServiceKey).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return ServiceCatalog.All.Select(s =>
        {
            var setting = settings.GetValueOrDefault(s.Key);
            return new ServiceActivation(s.Key, s.Code, s.Name, s.Category, setting?.IsActive ?? false, setting?.IsVerified ?? false,
                questions.GetValueOrDefault(s.Key), documents.GetValueOrDefault(s.Key));
        }).ToList();
    }

    public async Task<OperationResult<ServiceActivation>> SetActiveAsync(string key, bool isActive, Guid userId, CancellationToken ct)
    {
        var service = ServiceCatalog.Find(key);
        if (service is null) return OperationResult<ServiceActivation>.NotFound("Service not found.");

        var row = await db.ServiceSettings.FirstOrDefaultAsync(s => s.ServiceKey == key, ct);
        if (row is null)
        {
            row = new ServiceSetting { ServiceKey = key };
            db.ServiceSettings.Add(row);
        }
        if (row.IsActive != isActive || db.Entry(row).State == EntityState.Added)
            db.Audit(userId, isActive ? AuditActions.ServiceActivated : AuditActions.ServiceDeactivated, note: $"{service.Code} {service.Name}");
        row.IsActive = isActive;
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedBy = userId;
        await db.SaveChangesAsync(ct);
        return OperationResult<ServiceActivation>.Success((await ListAllAsync(ct)).Single(s => s.Key == key));
    }

    /// One service's questions and documents, only while it is active.
    public async Task<OperationResult<ServiceDefinition>> GetActiveAsync(string key, CancellationToken ct) =>
        await IsActiveAsync(key, ct) ? await content.GetDefinitionAsync(key, ct) : NotOffered<ServiceDefinition>();

    public async Task<OperationResult<RequirementsResult>> RequirementsAsync(
        string key, IReadOnlyDictionary<string, string> answers, CancellationToken ct) =>
        await IsActiveAsync(key, ct) ? await content.RequirementsAsync(key, answers, ct) : NotOffered<RequirementsResult>();

    private Task<bool> IsActiveAsync(string key, CancellationToken ct) =>
        db.ServiceSettings.AnyAsync(s => s.ServiceKey == key && s.IsActive, ct);

    private async Task<List<string>> ActiveKeysAsync(CancellationToken ct) =>
        await db.ServiceSettings.Where(s => s.IsActive).Select(s => s.ServiceKey).ToListAsync(ct);

    private static OperationResult<T> NotOffered<T>() =>
        OperationResult<T>.NotFound("This service is not active. The admin can turn it on in Config > Services.");
}
