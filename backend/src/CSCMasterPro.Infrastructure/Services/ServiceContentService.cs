using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Services;

/// Questions and documents per service, from the database tables (ServiceQuestions,
/// QuestionOptions, ServiceDocuments). The service list itself (code, name, charges)
/// stays in <see cref="ServiceCatalog"/>; its drafts are copied in once as starting data.
public class ServiceContentService(CscDbContext db)
{
    /// Copies the starting drafts into the tables for every service not yet seeded.
    /// Runs at startup; a service is seeded once, so the admin's edits (even deleting
    /// everything) are never overwritten.
    public async Task<int> SeedAsync(CancellationToken ct)
    {
        var seeded = await db.ServiceSettings.Where(s => s.ContentSeeded).Select(s => s.ServiceKey).ToListAsync(ct);
        var count = 0;
        foreach (var service in ServiceCatalog.All.Where(s => !seeded.Contains(s.Key)))
        {
            var setting = await db.ServiceSettings.FirstOrDefaultAsync(s => s.ServiceKey == service.Key, ct);
            if (setting is null)
            {
                setting = new ServiceSetting { ServiceKey = service.Key, UpdatedAt = DateTimeOffset.UtcNow };
                db.ServiceSettings.Add(setting);
            }
            if (!await db.ServiceQuestions.AnyAsync(q => q.ServiceKey == service.Key, ct) &&
                !await db.ServiceDocuments.AnyAsync(d => d.ServiceKey == service.Key, ct))
                AddRows(service.Key, service.Questions, service.Documents);
            setting.ContentSeeded = true;
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    /// The questions and documents of one service, in order.
    public async Task<(List<ServiceQuestion> Questions, List<DocumentRequirement> Documents)> LoadAsync(string key, CancellationToken ct)
    {
        var questions = await db.ServiceQuestions.AsNoTracking().Include(q => q.Options)
            .Where(q => q.ServiceKey == key).OrderBy(q => q.SortOrder).ToListAsync(ct);
        var documents = await db.ServiceDocuments.AsNoTracking()
            .Where(d => d.ServiceKey == key).OrderBy(d => d.SortOrder).ToListAsync(ct);
        return (
            questions.Select(q => new ServiceQuestion(q.Key, q.Text,
                q.Options.OrderBy(o => o.SortOrder).Select(o => new AnswerOption(o.Value, o.Label)).ToList())).ToList(),
            documents.Select(d => new DocumentRequirement(d.Key, d.Name, d.Note, d.Optional, d.WhenQuestionKey,
                d.WhenQuestionKey is null ? null : d.WhenAnswers, d.Whose, d.FrontAndBack, d.Stage, d.Ocr)).ToList());
    }

    public async Task<OperationResult<ServiceDefinition>> GetDefinitionAsync(string key, CancellationToken ct)
    {
        var s = ServiceCatalog.Find(key);
        if (s is null) return OperationResult<ServiceDefinition>.NotFound("Service not found.");
        var (questions, documents) = await LoadAsync(key, ct);
        var verified = await db.ServiceSettings.AnyAsync(x => x.ServiceKey == key && x.IsVerified, ct);
        return OperationResult<ServiceDefinition>.Success(s with { Questions = questions, Documents = documents, Verified = verified });
    }

    /// Documents needed for these answers. A conditional document is listed only when
    /// its question is answered with a matching value; unanswered questions are named.
    public async Task<OperationResult<RequirementsResult>> RequirementsAsync(
        string key, IReadOnlyDictionary<string, string> answers, CancellationToken ct)
    {
        if (ServiceCatalog.Find(key) is null) return OperationResult<RequirementsResult>.NotFound("Service not found.");
        var (questions, documents) = await LoadAsync(key, ct);

        var errors = new Dictionary<string, string>();
        foreach (var (q, a) in answers)
        {
            var question = questions.FirstOrDefault(x => x.Key == q);
            if (question is null) errors[q] = "Unknown question.";
            else if (question.Options.All(o => o.Value != a)) errors[q] = "Not one of the answers.";
        }
        if (errors.Count > 0) return OperationResult<RequirementsResult>.Invalid(errors);

        var needed = documents
            .Where(d => d.WhenQuestion is null ||
                        (answers.TryGetValue(d.WhenQuestion, out var a) && (d.WhenAnswers ?? []).Contains(a)))
            .ToList();
        var unanswered = questions.Where(q => !answers.ContainsKey(q.Key)).Select(q => q.Key).ToList();
        return OperationResult<RequirementsResult>.Success(new RequirementsResult(needed, unanswered));
    }

    /// Home-page cards for these services (in the shop's priority order).
    public async Task<List<ServiceSummary>> SummariesAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var questionCounts = await db.ServiceQuestions.Where(q => keys.Contains(q.ServiceKey))
            .GroupBy(q => q.ServiceKey).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var alwaysDocs = await db.ServiceDocuments.Where(d => keys.Contains(d.ServiceKey) && d.WhenQuestionKey == null && !d.Optional
                                                              && d.Stage == DocumentStages.Start)
            .GroupBy(d => d.ServiceKey).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var verified = await db.ServiceSettings.Where(s => keys.Contains(s.ServiceKey) && s.IsVerified).Select(s => s.ServiceKey).ToListAsync(ct);

        return ServiceCatalog.All.Where(s => keys.Contains(s.Key)).Select(s => new ServiceSummary(
            s.Key, s.Code, s.Name, s.Category, s.PortalKey, s.Description, s.DepartmentCharge, s.ServiceCharge, s.ChargeNote,
            questionCounts.GetValueOrDefault(s.Key), alwaysDocs.GetValueOrDefault(s.Key), verified.Contains(s.Key))).ToList();
    }

    // ---------- Editor (Config > Services) ----------

    public async Task<OperationResult<ServiceContent>> GetForEditAsync(string key, CancellationToken ct)
    {
        var s = ServiceCatalog.Find(key);
        if (s is null) return OperationResult<ServiceContent>.NotFound("Service not found.");
        var (questions, documents) = await LoadAsync(key, ct);
        var verified = await db.ServiceSettings.AnyAsync(x => x.ServiceKey == key && x.IsVerified, ct);
        return OperationResult<ServiceContent>.Success(new ServiceContent(s.Key, s.Code, s.Name, verified, questions, documents));
    }

    /// Replaces the service's questions and documents in one go, after the rules pass.
    public async Task<OperationResult<ServiceContent>> SaveAsync(string key, ServiceContentSaveRequest request, Guid userId, CancellationToken ct)
    {
        var s = ServiceCatalog.Find(key);
        if (s is null) return OperationResult<ServiceContent>.NotFound("Service not found.");

        var rules = ServiceContentRules.Normalize(request.Questions ?? [], request.Documents ?? []);
        if (rules.Errors.Count > 0) return OperationResult<ServiceContent>.Invalid(rules.Errors);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.ServiceQuestions.RemoveRange(await db.ServiceQuestions.Where(q => q.ServiceKey == key).ToListAsync(ct));
        db.ServiceDocuments.RemoveRange(await db.ServiceDocuments.Where(d => d.ServiceKey == key).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        AddRows(key, rules.Questions, rules.Documents);

        var setting = await db.ServiceSettings.FirstOrDefaultAsync(x => x.ServiceKey == key, ct);
        if (setting is null)
        {
            setting = new ServiceSetting { ServiceKey = key };
            db.ServiceSettings.Add(setting);
        }
        setting.IsVerified = request.Verified;
        setting.ContentSeeded = true;
        setting.UpdatedAt = DateTimeOffset.UtcNow;
        setting.UpdatedBy = userId;
        db.Audit(userId, AuditActions.ServiceContentSaved,
            note: $"{s.Code}: {rules.Questions.Count} question(s), {rules.Documents.Count} document(s){(request.Verified ? ", checked" : "")}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return OperationResult<ServiceContent>.Success(new ServiceContent(s.Key, s.Code, s.Name, request.Verified, rules.Questions, rules.Documents));
    }

    /// Adds the rows (the caller saves); used by the editor, the seed and ServiceSetupTransferService.
    internal void AddRows(string serviceKey, IReadOnlyList<ServiceQuestion> questions, IReadOnlyList<DocumentRequirement> documents)
    {
        for (var i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var row = new ServiceQuestionRow { Id = Guid.NewGuid(), ServiceKey = serviceKey, Key = q.Key, Text = q.Text, SortOrder = i };
            for (var j = 0; j < q.Options.Count; j++)
                row.Options.Add(new QuestionOptionRow { Id = Guid.NewGuid(), QuestionId = row.Id, Value = q.Options[j].Value, Label = q.Options[j].Label, SortOrder = j });
            db.ServiceQuestions.Add(row);
        }
        for (var i = 0; i < documents.Count; i++)
        {
            var d = documents[i];
            db.ServiceDocuments.Add(new ServiceDocumentRow
            {
                Id = Guid.NewGuid(), ServiceKey = serviceKey, Key = d.Key, Name = d.Name, Note = d.Note, Whose = d.Whose,
                Optional = d.Optional, FrontAndBack = d.FrontAndBack, Stage = d.Stage, Ocr = d.Reads, WhenQuestionKey = d.WhenQuestion, WhenAnswers = (d.WhenAnswers ?? []).ToList(), SortOrder = i,
            });
        }
    }
}
