using CSCMasterPro.Infrastructure.Robots;
using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Agents;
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
    AadhaarDisplay? display = null, IShopAgent? agent = null, CurrentAgent? currentAgent = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ApplicationFolder folder = new(storage);

    public async Task<OperationResult<ApplicationDto>> CreateAsync(CreateApplicationRequest r, Guid userId, CancellationToken ct)
    {
        var requirements = await services.RequirementsAsync(r.ServiceKey, r.Answers, ct);
        if (requirements.Status != ResultStatus.Success) return Fail<ApplicationDto>(requirements);
        if (requirements.Value!.UnansweredQuestions.Count > 0)
            return OperationResult<ApplicationDto>.Invalid(
                requirements.Value.UnansweredQuestions.ToDictionary(q => q, _ => "Answer this question first."));

        var now = DateTimeOffset.UtcNow;
        var service = ServiceCatalog.Find(r.ServiceKey)!;
        // The shop PC this was started on (the operator's own PC: header X-Agent-Id).
        var pc = currentAgent?.Id is { } agentId ? await db.ShopAgents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct) : null;
        var job = new Job
        {
            AgentId = pc?.Id, AgentName = pc?.Name,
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
        // The PC names now (a renamed key shows its new name); the stored name when the key was deleted.
        var pcNames = await db.ShopAgents.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        foreach (var j in jobs)
        {
            var service = ServiceCatalog.Find(j.ServiceTypeKey);
            var slots = await SlotsAsync(j, ct);
            var name = slots.Where(s => IsAadhaarSlot(s.DocumentKey) && s.Upload is not null)
                .SelectMany(s => s.Upload!.Fields).FirstOrDefault(f => f.Key == CanonicalKeys.NameEn)?.Value;
            list.Add(new ApplicationListItem(j.Id, service?.Code ?? j.ServiceTypeKey, service?.Name ?? j.ServiceTypeKey, j.Status,
                slots.Count(NeededNow), slots.Count(s => NeededNow(s) && s.Upload is not null), j.CreatedAt, j.UpdatedAt,
                j.PortalStage, name ?? j.FolderLabel, j.Mobile, j.AgentId is { } pcId && pcNames.TryGetValue(pcId, out var pcName) ? pcName : j.AgentName));
        }
        return list;
    }

    /// The operator names this application's folder on the shop PC (Print: one folder per application). By default a
    /// name another application already uses is refused. Modes: "check" (only say whether it is free), "replace" (this
    /// application takes the name; the one that had it goes back to its automatic name), "number" (the name, or the
    /// first free "name 2", "name 3" ...; names in <paramref name="exclude"/> are folders already on the shop PC).
    /// Empty name: the automatic name.
    public async Task<OperationResult<ApplicationDto>> SetFolderNameAsync(
        Guid id, string? name, CancellationToken ct, string? mode = null, IReadOnlyList<string>? exclude = null)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var label = string.IsNullOrWhiteSpace(name) ? null : ApplicationFolder.SafeFolderLabel(name);
        if (label is { Length: > 56 }) return OperationResult<ApplicationDto>.Invalid("The folder name is too long (56 letters at most).");
        if (label is not null)
        {
            var others = await db.Jobs.Where(j => j.Id != id && j.FolderLabel != null).Select(j => new { j.Id, j.FolderLabel }).ToListAsync(ct);
            bool Held(string l) => others.Any(o => string.Equals(o.FolderLabel, l, StringComparison.OrdinalIgnoreCase));
            bool Taken(string l) => Held(l) || (exclude?.Any(x => string.Equals(x, l, StringComparison.OrdinalIgnoreCase)) ?? false);
            switch (mode)
            {
                case "check":
                    return Held(label)
                        ? OperationResult<ApplicationDto>.Conflict("Another application already uses this folder name.")
                        : await GetAsync(id, ct);
                case "replace":
                    foreach (var o in others.Where(o => string.Equals(o.FolderLabel, label, StringComparison.OrdinalIgnoreCase)))
                    {
                        var other = await db.Jobs.FirstAsync(j => j.Id == o.Id, ct);
                        other.FolderLabel = null;   // back to its automatic name
                    }
                    break;
                case "number":
                    if (Taken(label))
                    {
                        var n = 2;
                        while (Taken($"{label} {n}")) n++;
                        label = $"{label} {n}";
                    }
                    break;
                default:
                    if (Held(label)) return OperationResult<ApplicationDto>.Conflict("Another application already uses this folder name. Give this one its own.");
                    break;
            }
        }
        job.FolderLabel = label;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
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
            aadhaarDocs.Any(d => d.DocumentNumberEncrypted is not null), job.CanNumber,
            job.Documents.Count > 0 || Directory.Exists(folder.PathFor(job)) ? folder.PathFor(job) : null,
            service is not null && PortalFormMaps.ServiceForms.ContainsKey(service.Code),
            job.DocumentsCompletedAt is not null, job.AlreadyApplied, job.PortalStage, job.Mobile,
            ApplicationFolder.FolderName(job), await ShopPcFoldersAsync(job, ct)));
    }

    /// The folders on shop PCs holding this application's uploads, from the paths the agents gave.
    private async Task<List<ShopPcFolder>> ShopPcFoldersAsync(Job job, CancellationToken ct)
    {
        var ids = job.Documents.Select(d => d.CustomerDocumentId).ToList();
        var files = await db.CustomerDocuments.AsNoTracking().Where(c => ids.Contains(c.Id) && c.LocalPath != null)
            .Select(c => new { c.LocalPath, c.AgentId }).ToListAsync(ct);
        var names = await db.ShopAgents.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        // A Windows path, also when the server runs on Linux: cut at the last separator by hand.
        return files.Select(f => new ShopPcFolder(f.LocalPath![..Math.Max(0, f.LocalPath!.LastIndexOfAny(['\\', '/']))],
                f.AgentId is { } pc && names.TryGetValue(pc, out var name) ? name : null))
            .Where(f => f.Path.Length > 0).Distinct().OrderBy(f => f.Pc).ThenBy(f => f.Path).ToList();
    }

    /// The operator pressed Complete on the documents step: every required start document is
    /// uploaded (and checked by the operator). The next step (e-Sevai login) opens then.
    public async Task<OperationResult<ApplicationDto>> CompleteDocumentsAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var missing = (await SlotsAsync(job, ct)).Where(s => NeededNow(s) && s.Upload is null).ToList();
        if (missing.Count > 0)
            return OperationResult<ApplicationDto>.Invalid($"Still to upload: {string.Join(", ", missing.Select(s => s.Side == DocumentSide.Single ? s.Name : $"{s.Name} - {s.Side}"))}.");
        job.DocumentsCompletedAt ??= DateTimeOffset.UtcNow;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        db.Audit(userId, "application.documents_completed", note: $"application {id}");
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// Uploads (or replaces) the file in one slot. Photos, signatures and PDFs are stored
    /// without reading; ID images are read (Aadhaar QR, OCR).
    public async Task<OperationResult<ApplicationDto>> UploadAsync(
        Guid id, string documentKey, DocumentSide side, byte[] content, string fileName, string contentType,
        Guid userId, CancellationToken ct, string? shopPcPath = null)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var slot = (await SlotsAsync(job, ct)).FirstOrDefault(s => s.DocumentKey == documentKey && s.Side == side);
        if (slot is null) return OperationResult<ApplicationDto>.Invalid("This document is not needed for this application.");

        var scan = !slot.Ocr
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
        // The full picture goes to the shop PC's folder; the server keeps a compressed copy. With no
        // agent connected now, the copy is sent to a shop PC when one connects (SendToShopPcAsync).
        if (shopPcPath is { Length: > 0 and <= 500 } && (currentAgent?.Id ?? agent?.Status.Id) is { } pc)
            (stored.LocalPath, stored.AgentId) = (shopPcPath, pc);   // this PC's browser already saved the full picture there
        await KeepOnShopPcAsync(agent, job, documentKey, side, stored, ct);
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
        await CopyToFolderAsync(job, documentKey, side, stored, ct);
        await UpdateStatusAsync(job, ct);
        return await GetAsync(id, ct);
    }

    /// Plain copy of the stored file (as stored: turned upright) in the application's folder.
    private async Task CopyToFolderAsync(Job job, string documentKey, DocumentSide side, CustomerDocument stored, CancellationToken ct)
    {
        var content = await store.ReadFileAsync(stored.StoredFileName, ct);
        if (content is not null) await folder.SaveAsync(job, documentKey, side, content, stored.ContentType, ct);
    }

    /// Writes the folder copies missing for uploads made before copies were kept (at startup).
    public async Task<int> CopyMissingToFoldersAsync(CancellationToken ct)
    {
        var copied = 0;
        foreach (var job in await db.Jobs.Include(j => j.Documents).Where(j => j.Documents.Count > 0).ToListAsync(ct))
            foreach (var doc in job.Documents.Where(d => !folder.Has(job, d.DocumentKey, d.Side)))
            {
                var stored = await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
                if (stored is null) continue;
                await CopyToFolderAsync(job, doc.DocumentKey, doc.Side, stored, ct);
                copied++;
            }
        return copied;
    }

    /// Upload through the Shop Agent: the agent opens the Windows "Open" dialog on the shop
    /// PC, keeps the picked file in its folder and reads it there. Only the path and the
    /// details read and a compressed copy come here; the full picture stays on the shop PC.
    public async Task<OperationResult<ApplicationDto>> UploadFromAgentAsync(
        Guid id, string documentKey, DocumentSide side, Guid userId, CancellationToken ct)
    {
        if (agent is null || !agent.Status.Online) return OperationResult<ApplicationDto>.Invalid(AgentOffline);
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var slot = (await SlotsAsync(job, ct)).FirstOrDefault(s => s.DocumentKey == documentKey && s.Side == side);
        if (slot is null) return OperationResult<ApplicationDto>.Invalid("This document is not needed for this application.");

        var title = side == DocumentSide.Single ? slot.Name : $"{slot.Name} - {side}";
        var read = await agent.PickAndReadAsync(new AgentPickRequest(
            ApplicationFolder.FolderName(job), ApplicationFolder.BaseName(documentKey, side), ExpectedCard(documentKey),
            slot.Ocr, title), ct);
        if (read.Cancelled) return await GetAsync(id, ct);   // the operator closed the dialog
        if (read.Error is { } error || read.Path is null) return OperationResult<ApplicationDto>.Invalid(read.Error ?? "The agent did not save the file.");

        var existing = job.Documents.FirstOrDefault(d => d.DocumentKey == documentKey && d.Side == side);
        if (existing is not null) await RemoveFileAsync(existing, ct);   // the agent already replaced the file itself

        var now = DateTimeOffset.UtcNow;
        var aadhaar = read.AadhaarNumber;
        var stored = new CustomerDocument
        {
            Id = Guid.NewGuid(), Type = read.Type, OriginalFileName = read.FileName ?? Path.GetFileName(read.Path),
            ContentType = read.ContentType ?? "application/octet-stream", StoredFileName = "", LocalPath = read.Path,
            DocumentNumberMasked = read.Masked, AgentId = agent.Status.Id,   // the PC that keeps the image
            DocumentNumberEncrypted = aadhaar is not null ? store.ProtectAadhaar(aadhaar) : null,
            AadhaarHash = aadhaar is not null ? store.AadhaarLookupCode(aadhaar) : null,
            UploadedAt = now, UploadedBy = userId,
            DeleteAfter = null,   // no image here; the row keeps the encrypted number and the path
        };
        if (read.Copy is { Length: > 0 } copy) await KeepServerCopyAsync(stored, copy, ct);
        db.CustomerDocuments.Add(stored);
        db.JobDocuments.Add(new JobDocument
        {
            Id = Guid.NewGuid(), JobId = job.Id, DocumentKey = documentKey, Side = side, CustomerDocumentId = stored.Id,
            FieldsJson = JsonSerializer.Serialize(SlotFields(documentKey, side, read.Fields), Json),
            WarningsJson = JsonSerializer.Serialize(read.Warnings, Json),
            OcrText = read.OcrText,
            UploadedAt = now, UploadedBy = userId,
        });
        job.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
        if (stored.StoredFileName.Length > 0) await CopyToFolderAsync(job, documentKey, side, stored, ct);
        await UpdateStatusAsync(job, ct);
        return await GetAsync(id, ct);
    }

    /// Opens an upload kept on the shop PC in the agent's viewer window (rotate, zoom, Read again).
    public async Task<OperationResult> ViewOnAgentAsync(Guid id, Guid jobDocumentId, CancellationToken ct)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        var stored = doc is null ? null : await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (doc is null || stored is null) return OperationResult.NotFound("Upload not found.");
        if (stored.LocalPath is null) return OperationResult.Invalid("This file is kept on the server; use View.");
        if (agent is null || !agent.Status.Online) return OperationResult.Invalid(AgentOffline);
        if (stored.AgentId is { } owner && owner != agent.Status.Id)
            return OperationResult.Invalid($"This image is kept on another shop PC ({agent.ForAgent(owner).Status.Label ?? "its agent is offline"}). Open the application on that PC to view it.");
        var read = await ReadsAsync(id, doc.DocumentKey, ct) && !DocumentIntakeService.IsPdf(stored.LocalPath, stored.ContentType);
        await agent.ViewAsync(new AgentViewRequest(id, jobDocumentId, stored.LocalPath, stored.OriginalFileName, ExpectedCard(doc.DocumentKey), read), ct);
        return OperationResult.Success();
    }

    /// The agent read an upload again (after the operator turned it in the viewer). Details
    /// the operator typed are kept, as with Read again on the server.
    public async Task<OperationResult> ApplyAgentRereadAsync(Guid id, Guid jobDocumentId, AgentReading read, CancellationToken ct)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        var stored = doc is null ? null : await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (doc is null || stored is null) return OperationResult.NotFound("Upload not found.");
        if (read.Error is { } error) return OperationResult.Invalid(error);

        var typed = (JsonSerializer.Deserialize<List<ExtractedField>>(doc.FieldsJson, Json) ?? [])
            .Where(f => f.Source == FieldSource.Operator).ToList();
        var fields = new List<ExtractedField>(typed);
        foreach (var f in SlotFields(doc.DocumentKey, doc.Side, read.Fields))
            if (fields.All(x => x.Key != f.Key)) fields.Add(f);
        doc.FieldsJson = JsonSerializer.Serialize(fields, Json);
        doc.WarningsJson = JsonSerializer.Serialize(read.Warnings, Json);
        doc.OcrText = read.OcrText;
        stored.Type = read.Type;
        if (read.Path is not null) stored.LocalPath = read.Path;
        if (read.Copy is { Length: > 0 } copy) await KeepServerCopyAsync(stored, copy, ct);
        if (read.AadhaarNumber is { } aadhaar)
        {
            stored.DocumentNumberEncrypted = store.ProtectAadhaar(aadhaar);
            stored.AadhaarHash = store.AadhaarLookupCode(aadhaar);
            stored.DocumentNumberMasked = read.Masked;
        }
        var job = await db.Jobs.FirstAsync(j => j.Id == id, ct);
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        if (read.Copy is { Length: > 0 }) await CopyToFolderAsync(job, doc.DocumentKey, doc.Side, stored, ct);
        return OperationResult.Success();
    }

    /// The server's own (compressed, encrypted) copy of an upload whose full picture is on a shop PC.
    /// Kept Storage:RetentionDays; the record and the path stay after it is removed.
    private async Task KeepServerCopyAsync(CustomerDocument stored, byte[] copy, CancellationToken ct)
    {
        var old = stored.StoredFileName;
        stored.StoredFileName = await store.SaveFileAsync(copy, ct);
        if (old.Length > 0) store.DeleteFile(old);
        stored.ContentType = copy is [0xFF, 0xD8, ..] ? "image/jpeg" : stored.ContentType;
        stored.DeleteAfter = DateTimeOffset.UtcNow.AddDays(storage.RetentionDays);
    }

    /// Sends the server's picture of an upload to a shop PC's folder (when that PC's agent can take it),
    /// then leaves only a compressed copy here.
    /// onlyIfKept: leave the server's picture as it is when the PC did not take it.
    private async Task KeepOnShopPcAsync(IShopAgent? target, Job job, string documentKey, DocumentSide side, CustomerDocument stored,
        CancellationToken ct, bool onlyIfKept = false)
    {
        if (await store.ReadFileAsync(stored.StoredFileName, ct) is not { } full) return;
        if (stored.LocalPath is null && CanSave(target?.Status))
        {
            try
            {
                var path = await target!.SaveAsync(new AgentSaveRequest(
                    ApplicationFolder.FolderName(job), ApplicationFolder.BaseName(documentKey, side), full), ct);
                if (path is not null) (stored.LocalPath, stored.AgentId) = (path, target.Status.Id);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { /* not saved there: sent again later */ }
        }
        if (onlyIfKept && stored.LocalPath is null) return;
        var (small, jpeg) = ImageTools.ServerCopy(full);
        if (small == full) return;
        var old = stored.StoredFileName;
        stored.StoredFileName = await store.SaveFileAsync(small, ct);
        store.DeleteFile(old);
        if (jpeg) stored.ContentType = "image/jpeg";
    }

    /// Can this agent keep a picture sent to it? (0.2.6 and later.)
    public static bool CanSave(AgentStatus? status) =>
        status is { Online: true, FolderWritable: true } && Version.TryParse(status.Version, out var v) && v >= new Version(0, 2, 6);

    /// Uploads that no shop PC has yet (made while no agent was connected, or before agents kept
    /// them) are sent to this PC. Returns how many it took.
    public async Task<int> SendToShopPcAsync(IShopAgent target, CancellationToken ct, int max = 20)
    {
        if (!CanSave(target.Status)) return 0;
        var waiting = await (from d in db.JobDocuments
                             join c in db.CustomerDocuments on d.CustomerDocumentId equals c.Id
                             where c.LocalPath == null && c.StoredFileName != ""
                             select new { Doc = d, Stored = c }).Take(max).ToListAsync(ct);
        var sent = 0;
        foreach (var w in waiting)
        {
            var job = await db.Jobs.FirstAsync(j => j.Id == w.Doc.JobId, ct);
            await KeepOnShopPcAsync(target, job, w.Doc.DocumentKey, w.Doc.Side, w.Stored, ct, onlyIfKept: true);
            if (w.Stored.LocalPath is null) continue;
            await db.SaveChangesAsync(ct);
            await CopyToFolderAsync(job, w.Doc.DocumentKey, w.Doc.Side, w.Stored, ct);
            sent++;
        }
        return sent;
    }

    private const string AgentOffline =
        "The Shop Agent is not connected. Start CSCMasterPro Agent on this PC (tray icon) and try again.";

    public async Task<OperationResult<ApplicationDto>> RemoveAsync(Guid id, string documentKey, DocumentSide side, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        var doc = job.Documents.FirstOrDefault(d => d.DocumentKey == documentKey && d.Side == side);
        if (doc is null) return OperationResult<ApplicationDto>.NotFound("Nothing uploaded in this slot.");
        var storedDoc = await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        var localPath = storedDoc?.LocalPath;
        var owner = storedDoc?.AgentId;
        await RemoveFileAsync(doc, ct);
        folder.Delete(job, documentKey, side);
        // Kept on the shop PC: the agent deletes it (when not connected, the file stays there).
        // The owning PC's agent deletes it, never another PC's.
        var keeper = owner is { } o ? agent?.ForAgent(o) : agent;
        if (localPath is not null && keeper is { Status.Online: true })
            try { await keeper.DeleteAsync(localPath, ct); } catch (Exception) when (!ct.IsCancellationRequested) { }
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await UpdateStatusAsync(job, ct);
        return await GetAsync(id, ct);
    }

    /// Deletes an application (the operator confirmed twice) from the database: its uploads' records,
    /// its history and the application. The pictures on the shop PC (the application folder and the
    /// Shop Agent's files) are kept. Only on the VPS server (Storage:DeleteFilesWithApplication) are
    /// the server's own copies deleted too. Audited.
    public async Task<OperationResult> DeleteAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).Include(j => j.History).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult.NotFound("Application not found.");
        var ids = job.Documents.Select(d => d.CustomerDocumentId).ToList();
        var stored = await db.CustomerDocuments.Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        var serverFiles = stored.Where(c => c.StoredFileName.Length > 0).Select(c => c.StoredFileName).ToList();
        var folderPath = folder.PathFor(job);

        db.CustomerDocuments.RemoveRange(stored);
        db.JobDocuments.RemoveRange(job.Documents);
        db.JobStatusChanges.RemoveRange(job.History);
        db.Jobs.Remove(job);
        var service = ServiceCatalog.Find(job.ServiceTypeKey);
        db.Audit(userId, "application.deleted",
            note: $"application {id}: {service?.Code ?? job.ServiceTypeKey}, {ids.Count} upload(s), stage {job.PortalStage}, CAN {job.CanNumber ?? "-"}");
        await db.SaveChangesAsync(ct);

        if (storage.DeleteFilesWithApplication)
        {
            foreach (var name in serverFiles) store.DeleteFile(name);
            try { if (Directory.Exists(folderPath)) Directory.Delete(folderPath, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file is open: left */ }
        }
        return OperationResult.Success();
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
    public async Task<OperationResult<ApplicationDto>> RereadAsync(Guid id, Guid jobDocumentId, int quarterTurns, CancellationToken ct, bool turnOnly = false, double angle = 0, CropBox? crop = null)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        if (doc is null) return OperationResult<ApplicationDto>.NotFound("Upload not found.");
        if (await db.CustomerDocuments.AnyAsync(c => c.Id == doc.CustomerDocumentId && c.LocalPath != null && c.StoredFileName == "", ct))
            return OperationResult<ApplicationDto>.Invalid("This image is on the shop PC: open it there, turn it and press Read again in the agent window.");
        if (turnOnly || !await ReadsAsync(id, doc.DocumentKey, ct))
        {
            // A photo or signature (or Save after a turn: the details stay as the operator has them) is only turned and stored that way (nothing to read).
            var turnedOk = await intake.TurnAsync(doc.CustomerDocumentId, quarterTurns, ct, angle, crop);
            if (turnedOk.Status != ResultStatus.Success) return OperationResult<ApplicationDto>.Invalid(turnedOk.Error ?? "Could not turn the picture.");
            var photoJob = await db.Jobs.FirstAsync(j => j.Id == id, ct);
            photoJob.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            if (await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct) is { } turnedPhoto)
                await CopyToFolderAsync(photoJob, doc.DocumentKey, doc.Side, turnedPhoto, ct);
            return await GetAsync(id, ct);
        }
        var scan = await intake.RereadAsync(doc.CustomerDocumentId, quarterTurns, ExpectedCard(doc.DocumentKey), ct, angle, crop);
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
        // The picture may have been turned: the copy follows the stored file.
        if (await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct) is { } turned)
            await CopyToFolderAsync(job, doc.DocumentKey, doc.Side, turned, ct);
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
        if (doc is null) return OperationResult<(byte[], string)>.NotFound("Document not found.");
        var stored = await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (stored is { LocalPath: not null, StoredFileName.Length: 0 })
            return OperationResult<(byte[], string)>.Invalid("This image is kept on the shop PC. Use 'Open on this PC'.");
        var content = stored is null ? null : await store.ReadFileAsync(stored.StoredFileName, ct);
        var contentType = stored?.ContentType ?? "";
        if (content is null)
        {
            // Encrypted copy expired or missing: resume from the application's folder.
            var job = await db.Jobs.FirstAsync(j => j.Id == id, ct);
            if (await folder.ReadAsync(job, doc.DocumentKey, doc.Side, ct) is not { } copy)
                return OperationResult<(byte[], string)>.NotFound("The file is missing on this PC.");
            (content, contentType) = copy;
        }
        db.Audit(userId, AuditActions.ApplicationDocumentViewed, documentId: stored?.Id, note: $"application {id}");
        await db.SaveChangesAsync(ct);
        return OperationResult<(byte[], string)>.Success((content, contentType));
    }

    /// The applicant's full Aadhaar for the portal's CAN search: typed by the operator, or
    /// read from the uploaded Aadhaar. Each use is audited; the number is never returned
    /// to the screen.
    /// The applicant's details for filling portal forms, from all of the application's uploads:
    /// what the operator typed first, then what was read, Aadhaar before ration card before
    /// the rest. Includes the full Aadhaar number (each use is logged).
    public async Task<OperationResult<Dictionary<string, string>>> ApplicantValuesAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<Dictionary<string, string>>.NotFound("Application not found.");
        static int Rank(JobDocument d) =>
            IsAadhaarSlot(d.DocumentKey) ? 0 : d.DocumentKey.Contains("ration", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        var fields = job.Documents.OrderBy(Rank).ThenBy(d => d.Side)
            .SelectMany(d => JsonSerializer.Deserialize<List<ExtractedField>>(d.FieldsJson, Json) ?? [])
            .ToList();
        var values = new Dictionary<string, string>();
        foreach (var f in fields.Where(f => f.Source == FieldSource.Operator).Concat(fields))
            if (!string.IsNullOrWhiteSpace(f.Value)) values.TryAdd(f.Key, f.Value);
        // The application's mobile number (given at step 1 or read from e-Sevai) comes first.
        if (job.Mobile is not null) values[CanonicalKeys.Mobile] = job.Mobile;
        // The answers to the service's questions, as "answer.<question key>".
        foreach (var (key, answer) in Answers(job)) values[$"answer.{key}"] = answer;

        var aadhaar = (await AadhaarDocumentsAsync(job, ct)).FirstOrDefault(d => d.DocumentNumberEncrypted is not null);
        if (aadhaar is not null)
        {
            values[CanonicalKeys.AadhaarNumber] = store.UnprotectAadhaar(aadhaar.DocumentNumberEncrypted!);
            db.Audit(userId, AuditActions.AadhaarUsedForCanSearch, job.CustomerId, note: $"application {id}: CAN registration form");
            await db.SaveChangesAsync(ct);
        }
        return OperationResult<Dictionary<string, string>>.Success(values);
    }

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

    /// The file of one upload for the portal robot, wherever it is kept. A picture the Shop Agent keeps on the
    /// shop PC is returned as its PATH only (the agent reads and prepares it there; the image never comes
    /// to the server). A copy the server keeps itself (encrypted, or the application's own folder) is
    /// returned with its bytes, which are sent to the shop PC for the upload.
    public async Task<RobotFile?> FileForPortalAsync(Guid id, Guid jobDocumentId, CancellationToken ct)
    {
        var doc = await db.JobDocuments.FirstOrDefaultAsync(d => d.Id == jobDocumentId && d.JobId == id, ct);
        if (doc is null) return null;
        var stored = await db.CustomerDocuments.FirstOrDefaultAsync(c => c.Id == doc.CustomerDocumentId, ct);
        if (stored is { StoredFileName.Length: > 0 } && await store.ReadFileAsync(stored.StoredFileName, ct) is { } server)
            return new RobotFile(null, server, stored.OriginalFileName);
        if (stored?.LocalPath is { Length: > 0 } local)
            return new RobotFile(local, null, Path.GetFileName(local));
        var job = await db.Jobs.FirstAsync(j => j.Id == id, ct);
        return await folder.ReadAsync(job, doc.DocumentKey, doc.Side, ct) is { } copy
            ? new RobotFile(null, copy.Content, stored?.OriginalFileName ?? doc.DocumentKey)
            : null;
    }

    /// The CAN registration details the operator checked (the Aadhaar number is not kept here).
    public async Task SaveCanFormAsync(Guid id, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return;
        job.CanFormJson = JsonSerializer.Serialize(values.Where(v => v.Key != "aadhaar").ToDictionary(v => v.Key, v => v.Value), Json);
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveServiceFormAsync(Guid id, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return;
        job.ServiceFormJson = JsonSerializer.Serialize(values, Json);
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public async Task<Dictionary<string, string>?> ServiceFormValuesAsync(Guid id, CancellationToken ct) =>
        await db.Jobs.Where(j => j.Id == id).Select(j => j.ServiceFormJson).FirstOrDefaultAsync(ct) is { } json
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json)
            : null;

    public async Task<Dictionary<string, string>?> CanFormValuesAsync(Guid id, CancellationToken ct) =>
        await db.Jobs.Where(j => j.Id == id).Select(j => j.CanFormJson).FirstOrDefaultAsync(ct) is { } json
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json)
            : null;

    /// Moves the application on after a step on the portal (never back): the form submitted on
    /// e-Sevai = Filling (documents and payment to come); payment page opened = WaitingForOperator.
    public async Task AdvanceAsync(Guid id, JobStatus to, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || job.Status >= to || job.Status == JobStatus.Cancelled) return;
        db.JobStatusChanges.Add(new JobStatusChange { Id = Guid.NewGuid(), JobId = job.Id, From = job.Status, To = to, At = DateTimeOffset.UtcNow });
        job.Status = to;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// A 10-digit Indian mobile number (spaces, +91 and a leading 0 allowed), or null.
    public static string? CleanMobile(string? text)
    {
        var digits = new string((text ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 12 && digits.StartsWith("91")) digits = digits[2..];
        if (digits.Length == 11 && digits.StartsWith('0')) digits = digits[1..];
        return digits.Length == 10 && digits[0] >= '6' ? digits : null;
    }

    /// The operator gives or corrects the applicant's mobile number.
    public async Task<OperationResult<ApplicationDto>> SetMobileAsync(Guid id, string? mobile, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        if (CleanMobile(mobile) is not { } m)
            return OperationResult<ApplicationDto>.Invalid(new Dictionary<string, string> { ["mobile"] = "Enter a 10-digit mobile number." });
        job.Mobile = m;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// A mobile number e-Sevai shows for this application (the CAN's): kept, replacing a typed one.
    /// Masked or partial numbers are ignored.
    public async Task MobileFromPortalAsync(Guid id, string? shown, CancellationToken ct)
    {
        if (CleanMobile(shown) is not { } m) return;
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || job.Mobile == m) return;
        job.Mobile = m;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// A step on e-Sevai is done: the stage moves on (never back; the operator can set it by hand).
    public async Task AdvanceStageAsync(Guid id, PortalStage to, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null || job.PortalStage >= to) return;
        job.PortalStage = to;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    /// The operator sets the stage by hand (a step was done on e-Sevai outside the app, or the app
    /// missed it). A Complete application is not changed. Audited with the operator's note.
    public async Task<OperationResult<ApplicationDto>> SetStageAsync(Guid id, SetStageRequest r, Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        if (job.PortalStage == PortalStage.Complete)
            return OperationResult<ApplicationDto>.Invalid("This application is Complete; its status is not changed.");
        if (!Enum.IsDefined(r.Stage)) return OperationResult<ApplicationDto>.Invalid("Pick a status.");
        db.Audit(userId, "application.stage_set", note: $"application {id}: {job.PortalStage} -> {r.Stage}{(string.IsNullOrWhiteSpace(r.Note) ? "" : $" ({r.Note.Trim()})")}");
        job.PortalStage = r.Stage;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// The acknowledgement after payment was printed: the application is Complete.
    public async Task<OperationResult<ApplicationDto>> PrintedAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult<ApplicationDto>.NotFound("Application not found.");
        if (job.PortalStage < PortalStage.PaymentMade)
            return OperationResult<ApplicationDto>.Invalid("The payment is not made yet.");
        if (job.PortalStage != PortalStage.Complete)
        {
            job.PortalStage = PortalStage.Complete;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            db.Audit(userId, "application.printed", note: $"application {id}");
            await db.SaveChangesAsync(ct);
        }
        return await GetAsync(id, ct);
    }

    /// alreadyApplied: e-Sevai said this service was already applied for with this CAN.
    public async Task<OperationResult> SaveCanAsync(Guid id, string? canNumber, CancellationToken ct, bool alreadyApplied = false)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, ct);
        if (job is null) return OperationResult.NotFound("Application not found.");
        job.CanNumber = string.IsNullOrWhiteSpace(canNumber) ? null : canNumber.Trim();
        job.AlreadyApplied = alreadyApplied;
        if (job.CanNumber is not null && job.PortalStage < PortalStage.CanRegistered) job.PortalStage = PortalStage.CanRegistered;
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
                        file.DocumentNumberEncrypted is not null, file.LocalPath is not null && file.StoredFileName.Length == 0),
                    d.Stage, d.Reads && !IsPictureOnly(d.Key)));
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
            if (stored.StoredFileName.Length > 0) store.DeleteFile(stored.StoredFileName);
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

    /// Is this application's document read (its service's "Read (OCR)" setting)?
    private async Task<bool> ReadsAsync(Guid jobId, string documentKey, CancellationToken ct)
    {
        var job = await db.Jobs.Include(j => j.Documents).FirstOrDefaultAsync(j => j.Id == jobId, ct);
        return job is not null && (await SlotsAsync(job, ct)).FirstOrDefault(s => s.DocumentKey == documentKey) is { Ocr: true };
    }

    /// Photos and signatures are pictures, not text to read.
    private static bool IsPictureOnly(string documentKey) =>
        documentKey.Contains("photo", StringComparison.OrdinalIgnoreCase) ||
        documentKey.Contains("signature", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> Answers(Job job) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(job.AnswersJson, Json) ?? [];

    private static OperationResult<T> Fail<T>(OperationResult other) => new()
        { Status = other.Status, Error = other.Error, FieldErrors = other.FieldErrors };
}
