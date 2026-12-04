using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Services;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Applications;

/// An application: service chosen -> questions answered -> one upload slot per needed
/// document (two, Front and Back, when the document is two-sided). Each upload is read
/// (Aadhaar QR / OCR) and stored encrypted; the next step fills the portal from it.
public class ApplicationService(
    CscDbContext db, ServiceAvailabilityService services, DocumentIntakeService intake, SecureStore store, StorageOptions storage,
    AadhaarDisplay? display = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<OperationResult<ApplicationDto>> CreateAsync(CreateApplicationRequest r, Guid userId, CancellationToken ct)
    {
        var requirements = await services.RequirementsAsync(r.ServiceKey, r.Answers, ct);
        if (requirements.Status != ResultStatus.Success) return Fail<ApplicationDto>(requirements);
        if (requirements.Value!.UnansweredQuestions.Count > 0)
            return OperationResult<ApplicationDto>.Invalid(
                requirements.Value.UnansweredQuestions.ToDictionary(q => q, _ => "Answer this question first."));

        var now = DateTimeOffset.UtcNow;
        var service = ServiceCatalog.Find(r.ServiceKey)!;
        var job = new Job
        {
            Id = Guid.NewGuid(), ServiceTypeKey = r.ServiceKey, AnswersJson = JsonSerializer.Serialize(r.Answers, Json),
            Status = JobStatus.Draft, ServiceCharge = service.ServiceCharge ?? 0, GovtFee = service.DepartmentCharge ?? 0,
            CreatedBy = userId, CreatedAt = now, UpdatedAt = now,
        };
        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);
        return await GetAsync(job.Id, ct);
    }

    public async Task<List<ApplicationListItem>> ListAsync(CancellationToken ct)
    {
        var jobs = await db.Jobs.AsNoTracking().Include(j => j.Documents)
            .OrderByDescending(j => j.CreatedAt).Take(100).ToListAsync(ct);
        var list = new List<ApplicationListItem>();
        foreach (var j in jobs)
        {
            var service = ServiceCatalog.Find(j.ServiceTypeKey);
            var slots = await SlotsAsync(j, ct);
            list.Add(new ApplicationListItem(j.Id, service?.Code ?? j.ServiceTypeKey, service?.Name ?? j.ServiceTypeKey, j.Status,
                slots.Count(NeededNow), slots.Count(s => NeededNow(s) && s.Upload is not null), j.CreatedAt, j.UpdatedAt));
        }
        return list;
    }

    public async Task<OperationResult<ApplicationDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var job = await db.Jobs.AsNoTracking().Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var service = ServiceCatalog.Find(job.ServiceTypeKey);
        var slots = await SlotsAsync(job, ct);
        var aadhaarDocs = await AadhaarDocumentsAsync(job, ct);
        return OperationResult<ApplicationDto>.Success(new ApplicationDto(
            job.Id, job.ServiceTypeKey, service?.Code ?? job.ServiceTypeKey, service?.Name ?? job.ServiceTypeKey, job.Status,
            Answers(job), slots, slots.Count(NeededNow), slots.Count(s => NeededNow(s) && s.Upload is not null),
            job.CreatedAt, job.UpdatedAt,
            await ShowAadhaarAsync(aadhaarDocs.FirstOrDefault(d => d.DocumentNumberEncrypted is not null)?.DocumentNumberEncrypted,
                aadhaarDocs.Select(d => d.DocumentNumberMasked).FirstOrDefault(m => m is not null), ct),
            aadhaarDocs.Any(d => d.DocumentNumberEncrypted is not null), job.CanNumber));
    }

    /// Uploads (or replaces) the file in one slot. Photos, signatures and PDFs are stored
    /// without reading; ID images are read (Aadhaar QR, OCR).
    public async Task<OperationResult<ApplicationDto>> UploadAsync(
        Guid id, string documentKey, DocumentSide side, byte[] content, string fileName, string contentType,
        Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var slot = (await SlotsAsync(job, ct)).FirstOrDefault(s => s.DocumentKey == documentKey && s.Side == side);
        if (slot is null) return OperationResult<ApplicationDto>.Invalid("This document is not needed for this application.");

        var scan = IsPictureOnly(documentKey)
            ? await intake.StoreAsync(content, fileName, contentType, userId, null, ct)
            : DocumentIntakeService.IsPdf(fileName, contentType)
                ? await intake.StoreAsync(content, fileName, contentType, userId, "PDF stored; it is not read automatically. Type its details if needed.", ct)
                : await intake.ScanAsync(content, fileName, contentType, userId, ct, ExpectedCard(documentKey));
        if (scan.Status != ResultStatus.Success) return Fail<ApplicationDto>(scan);

        // Kept as long as attached ID images (Storage:RetentionDays), not the 1-day unsaved-scan limit.
        var stored = await db.CustomerDocuments.FirstAsync(d => d.Id == scan.Value!.ScanId, ct);
        stored.DeleteAfter = DateTimeOffset.UtcNow.AddDays(storage.RetentionDays);

        var existing = job.Documents.FirstOrDefault(d => d.DocumentKey == documentKey && d.Side == side);
        if (existing is not null) await RemoveFileAsync(existing, ct);

        var now = DateTimeOffset.UtcNow;
        // Added to the set, not only to job.Documents: with its Id already set, EF would
        // otherwise take it for an existing row and UPDATE it.
        db.JobDocuments.Add(new JobDocument
        {
            Id = Guid.NewGuid(), JobId = job.Id, DocumentKey = documentKey, Side = side, CustomerDocumentId = stored.Id,
            FieldsJson = JsonSerializer.Serialize(SlotFields(documentKey, side, scan.Value!.Fields), Json),
            WarningsJson = JsonSerializer.Serialize(scan.Value.Warnings, Json),
            OcrText = scan.Value.OcrText,
            UploadedAt = now, UploadedBy = userId,
        });
        job.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        await UpdateStatusAsync(job, ct);
        return await GetAsync(id, ct);
    }

    public async Task<OperationResult<ApplicationDto>> RemoveAsync(Guid id, string documentKey, DocumentSide side, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var doc = job.Documents.FirstOrDefault(d => d.DocumentKey == documentKey && d.Side == side);
        if (doc is null) return OperationResult<ApplicationDto>.NotFound("Nothing uploaded in this slot.");
        await RemoveFileAsync(doc, ct);
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await UpdateStatusAsync(job, ct);
        return await GetAsync(id, ct);
    }

    /// The operator checked one upload and corrected what was read. Changed or added values
    /// become "Typed" (operator) with no confidence score; unchanged ones keep their source.
    public async Task<OperationResult<ApplicationDto>> CorrectFieldsAsync(
        Guid id, Guid jobDocumentId, CorrectFieldsRequest request, Guid userId, CancellationToken ct)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        if (doc is null) return OperationResult<ApplicationDto>.NotFound("Upload not found.");

        var errors = new Dictionary<string, string>();
        var aadhaar = request.AadhaarNumber?.Replace(" ", "");
        if (!string.IsNullOrEmpty(aadhaar))
        {
            if (!IsAadhaarSlot(doc.DocumentKey)) errors["aadhaarNumber"] = "This upload is not an Aadhaar card.";
            else if (!Documents.Parsers.Verhoeff.IsValidAadhaar(aadhaar)) errors["aadhaarNumber"] = "Not a valid Aadhaar number.";
        }
        foreach (var f in request.Fields)
        {
            if (f.Key == CanonicalKeys.AadhaarNumber) errors[f.Key] = "Type the full Aadhaar number in its own box.";
            else if (!CanonicalKeys.IsKnown(f.Key)) errors[f.Key] = "Unknown field.";
            else if ((f.Value ?? "").Length > 500) errors[f.Key] = "Too long.";
        }
        if (request.Fields.GroupBy(f => f.Key).Any(g => g.Count() > 1)) errors["_"] = "A field is listed twice.";
        if (errors.Count > 0) return OperationResult<ApplicationDto>.Invalid(errors);

        var before = (JsonSerializer.Deserialize<List<ExtractedField>>(doc.FieldsJson, Json) ?? []).ToDictionary(f => f.Key);
        var after = new List<ExtractedField>();
        foreach (var f in request.Fields)
        {
            var value = f.Value?.Trim() ?? "";
            if (value.Length == 0) continue;   // cleared: removed
            after.Add(before.TryGetValue(f.Key, out var old) && old.Value == value
                ? old
                : new ExtractedField(f.Key, value, FieldSource.Operator, 1f));
        }
        var job = await db.Jobs.FirstAsync(j => j.Id == id, ct);
        if (!string.IsNullOrEmpty(aadhaar))
        {
            // Full number: encrypted on the stored file; the last 4 digits follow it.
            var stored = await db.CustomerDocuments.FirstAsync(c => c.Id == doc.CustomerDocumentId, ct);
            stored.DocumentNumberEncrypted = store.ProtectAadhaar(aadhaar);
            stored.AadhaarHash = store.AadhaarLookupCode(aadhaar);
            stored.DocumentNumberMasked = DocumentIntakeService.Mask(aadhaar);
            db.Audit(userId, AuditActions.AadhaarTypedOnUpload, job.CustomerId, stored.Id, $"application {id}");
        }
        doc.FieldsJson = JsonSerializer.Serialize(after, Json);
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// Read one upload again, turned as the operator shows it (quarter turns clockwise).
    /// The picture is stored turned; details the operator typed are kept.
    public async Task<OperationResult<ApplicationDto>> RereadAsync(Guid id, Guid jobDocumentId, int quarterTurns, CancellationToken ct)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        if (doc is null) return OperationResult<ApplicationDto>.NotFound("Upload not found.");
        var scan = await intake.RereadAsync(doc.CustomerDocumentId, quarterTurns, ExpectedCard(doc.DocumentKey), ct);
        if (scan.Status != ResultStatus.Success) return Fail<ApplicationDto>(scan);

        var typed = (JsonSerializer.Deserialize<List<ExtractedField>>(doc.FieldsJson, Json) ?? [])
            .Where(f => f.Source == FieldSource.Operator).ToList();
        var fields = new List<ExtractedField>(typed);
        foreach (var f in SlotFields(doc.DocumentKey, doc.Side, scan.Value!.Fields))
            if (fields.All(x => x.Key != f.Key)) fields.Add(f);
        doc.FieldsJson = JsonSerializer.Serialize(fields, Json);
        doc.WarningsJson = JsonSerializer.Serialize(scan.Value.Warnings, Json);
        doc.OcrText = scan.Value.OcrText;
        var job = await db.Jobs.FirstAsync(j => j.Id == id, ct);
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// Shows the full Aadhaar number of one upload once, with a reason; every call is audited.
    public async Task<OperationResult<RevealAadhaarResponse>> RevealUploadAadhaarAsync(
        Guid id, Guid jobDocumentId, string reason, Guid userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return OperationResult<RevealAadhaarResponse>.Invalid(new Dictionary<string, string> { ["reason"] = "Say why the full number is needed." });
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        var stored = doc is null ? null : await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (stored?.DocumentNumberEncrypted is null)
            return OperationResult<RevealAadhaarResponse>.NotFound("The full Aadhaar number is not known for this upload.");
        var job = await db.Jobs.FirstAsync(j => j.Id == id, ct);
        db.Audit(userId, AuditActions.AadhaarRevealed, job.CustomerId, stored.Id, $"application {id}: {reason.Trim()}");
        await db.SaveChangesAsync(ct);
        return OperationResult<RevealAadhaarResponse>.Success(new RevealAadhaarResponse(store.UnprotectAadhaar(stored.DocumentNumberEncrypted)));
    }

    /// Full number when the shop shows full Aadhaar numbers (Config > Privacy), else masked.
    private async Task<string?> ShowAadhaarAsync(byte[]? encrypted, string? masked, CancellationToken ct) =>
        display is null ? masked : await display.ShowAsync(encrypted, masked, ct);

    /// Aadhaar slots: the applicant's, the earning member's, legal heirs', husband's, ...
    public static bool IsAadhaarSlot(string documentKey) => documentKey.Contains("aadhaar", StringComparison.OrdinalIgnoreCase);

    public async Task<OperationResult<(byte[] Content, string ContentType)>> GetFileAsync(
        Guid id, Guid jobDocumentId, Guid userId, CancellationToken ct)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        var stored = doc is null ? null : await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (stored is null) return OperationResult<(byte[], string)>.NotFound("Document not found.");
        var content = await store.ReadFileAsync(stored.StoredFileName, ct);
        if (content is null) return OperationResult<(byte[], string)>.NotFound("The file is missing on this PC.");
        db.Audit(userId, AuditActions.ApplicationDocumentViewed, documentId: stored.Id, note: $"application {id}");
        await db.SaveChangesAsync(ct);
        return OperationResult<(byte[], string)>.Success((content, stored.ContentType));
    }

    /// The applicant's full Aadhaar for the portal's CAN search: typed by the operator, or
    /// read from the uploaded Aadhaar. Each use is audited; the number is never returned
    /// to the screen.
    public async Task<OperationResult<string>> AadhaarForCanSearchAsync(Guid id, string? typed, Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<string>.NotFound("Application not found.");

        string? number = null;
        var digits = typed?.Replace(" ", "");
        if (!string.IsNullOrEmpty(digits))
        {
            if (!Documents.Parsers.Verhoeff.IsValidAadhaar(digits))
                return OperationResult<string>.Invalid(new Dictionary<string, string> { ["aadhaar"] = "Not a valid Aadhaar number." });
            number = digits;
        }
        else
        {
            var doc = (await AadhaarDocumentsAsync(job, ct)).FirstOrDefault(d => d.DocumentNumberEncrypted is not null);
            if (doc is not null) number = store.UnprotectAadhaar(doc.DocumentNumberEncrypted!);
        }
        if (number is null)
            return OperationResult<string>.Invalid(new Dictionary<string, string>
                { ["aadhaar"] = "The full Aadhaar number was not read from the upload. Type it." });

        db.Audit(userId, AuditActions.AadhaarUsedForCanSearch, job.CustomerId, note: $"application {id}");
        await db.SaveChangesAsync(ct);
        return OperationResult<string>.Success(number);
    }

    public async Task<OperationResult> SaveCanAsync(Guid id, string? canNumber, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult.NotFound("Application not found.");
        job.CanNumber = string.IsNullOrWhiteSpace(canNumber) ? null : canNumber.Trim();
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    private async Task<List<CustomerDocument>> AadhaarDocumentsAsync(Job job, CancellationToken ct)
    {
        // The applicant's own Aadhaar first.
        var ids = job.Documents.Where(d => d.DocumentKey == "aadhaar").Select(d => d.CustomerDocumentId).ToList();
        return await db.CustomerDocuments.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(ct);
    }

    /// Slots from the service's current document list and this application's answers.
    private async Task<List<UploadSlot>> SlotsAsync(Job job, CancellationToken ct)
    {
        var requirements = await services.RequirementsAsync(job.ServiceTypeKey, Answers(job), ct);
        if (requirements.Status != ResultStatus.Success) return [];
        var stored = await db.CustomerDocuments.AsNoTracking()
            .Where(c => job.Documents.Select(d => d.CustomerDocumentId).Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);

        var slots = new List<UploadSlot>();
        foreach (var d in requirements.Value!.Documents)
        {
            DocumentSide[] sides = d.FrontAndBack ? [DocumentSide.Front, DocumentSide.Back] : [DocumentSide.Single];
            foreach (var side in sides)
            {
                var up = job.Documents.FirstOrDefault(x => x.DocumentKey == d.Key && x.Side == side);
                var file = up is null ? null : stored.GetValueOrDefault(up.CustomerDocumentId);
                slots.Add(new UploadSlot(d.Key, side, d.Name, d.Note, d.Whose, d.WhoseLabel, d.Optional,
                    up is null || file is null ? null : new UploadedDocument(
                        up.Id, file.OriginalFileName, file.ContentType, file.Type,
                        await ShowAadhaarAsync(file.DocumentNumberEncrypted, file.DocumentNumberMasked, ct),
                        JsonSerializer.Deserialize<List<ExtractedField>>(up.FieldsJson, Json) ?? [],
                        JsonSerializer.Deserialize<List<string>>(up.WarningsJson, Json) ?? [], up.UploadedAt, up.OcrText,
                        file.DocumentNumberEncrypted is not null),
                    d.Stage));
            }
        }
        return slots;
    }

    private async Task UpdateStatusAsync(Job job, CancellationToken ct)
    {
        var slots = await SlotsAsync(job, ct);
        var ready = slots.Where(NeededNow).All(s => s.Upload is not null);
        var next = ready ? JobStatus.DocumentsReady : JobStatus.Draft;
        if (job.Status is JobStatus.Draft or JobStatus.DocumentsReady && job.Status != next)
        {
            db.JobStatusChanges.Add(new JobStatusChange
                { Id = Guid.NewGuid(), JobId = job.Id, From = job.Status, To = next, At = DateTimeOffset.UtcNow });
            job.Status = next;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task RemoveFileAsync(JobDocument doc, CancellationToken ct)
    {
        var stored = await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (stored is not null)
        {
            store.DeleteFile(stored.StoredFileName);
            db.CustomerDocuments.Remove(stored);
        }
        db.JobDocuments.Remove(doc);
    }

    /// Required now: not optional, and uploaded at the start (not just before payment).
    private static bool NeededNow(UploadSlot s) => !s.Optional && s.Stage == DocumentStages.Start;

    /// What is kept from a read: Aadhaar and ration card slots keep only that side's
    /// details (CardFields).
    private static IReadOnlyList<ExtractedField> SlotFields(string documentKey, DocumentSide side, IReadOnlyList<ExtractedField> fields) =>
        ExpectedCard(documentKey) is { } card ? CardFields.Keep(card, fields, side) : fields;

    /// The card an upload slot asks for, so an unclear image is still read as that card.
    private static DocumentType? ExpectedCard(string documentKey) =>
        IsAadhaarSlot(documentKey) ? DocumentType.AadhaarCard
        : documentKey.Contains("ration", StringComparison.OrdinalIgnoreCase) ? DocumentType.RationCard
        : documentKey.Contains("pan", StringComparison.OrdinalIgnoreCase) ? DocumentType.PanCard
        : documentKey.Contains("voter", StringComparison.OrdinalIgnoreCase) || documentKey.Contains("epic", StringComparison.OrdinalIgnoreCase) ? DocumentType.VoterId
        : null;

    /// Photos and signatures are pictures, not text to read.
    private static bool IsPictureOnly(string documentKey) =>
        documentKey.Contains("photo", StringComparison.OrdinalIgnoreCase) ||
        documentKey.Contains("signature", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> Answers(Job job) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(job.AnswersJson, Json) ?? [];

    private static OperationResult<T> Fail<T>(OperationResult other) => new()
        { Status = other.Status, Error = other.Error, FieldErrors = other.FieldErrors };
}
