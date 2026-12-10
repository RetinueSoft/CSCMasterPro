using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Applications;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace CSCMasterPro.Tests;

public class ApplicationTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    private async Task<(CscDbContext Db, ApplicationService Apps)> Setup(string? ocrText = null)
    {
        var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var services = new ServiceAvailabilityService(db, content);
        await services.SetActiveAsync("REV-103", true, _host.UserId, default);
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(ocrText), new AadhaarSecureQrDecoder(), _host.Storage);
        return (db, new ApplicationService(db, services, intake, _host.Store, _host.Storage));
    }

    [Fact]
    public async Task The_list_says_which_shop_PC_started_the_application_and_a_print_folder_gets_its_own_name()
    {
        var (db, _) = await Setup();
        await using var _ = db;
        var content = new ServiceContentService(db);
        var services = new ServiceAvailabilityService(db, content);
        await services.SetActiveAsync("PRT", true, _host.UserId, default);
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(null), new AadhaarSecureQrDecoder(), _host.Storage);
        // The operator's own PC: the agent key named "JPPC".
        var pc = new ShopAgent { Id = Guid.NewGuid(), Name = "JPPC", KeyHash = "x", CreatedAt = DateTimeOffset.UtcNow, CreatedBy = _host.UserId };
        db.ShopAgents.Add(pc);
        await db.SaveChangesAsync();
        var apps = new ApplicationService(db, services, intake, _host.Store, _host.Storage,
            currentAgent: new CSCMasterPro.Infrastructure.Agents.CurrentAgent { Id = pc.Id });

        var first = (await apps.CreateAsync(new CreateApplicationRequest("PRT", new Dictionary<string, string>()), _host.UserId, default)).Value!;
        var second = (await apps.CreateAsync(new CreateApplicationRequest("PRT", new Dictionary<string, string>()), _host.UserId, default)).Value!;

        Assert.All(await apps.ListAsync(default), item => Assert.Equal("JPPC", item.PcName));
        pc.Name = "Counter 1";   // a renamed key shows its new name
        await db.SaveChangesAsync();
        Assert.All(await apps.ListAsync(default), item => Assert.Equal("Counter 1", item.PcName));

        // One application, one folder: the operator's name is made safe; another application cannot take it.
        var named = await apps.SetFolderNameAsync(first.Id, "Raja Kumar/2", default);
        Assert.Equal("Raja Kumar_2", named.Value!.FolderName);
        Assert.Equal(ResultStatus.Conflict, (await apps.SetFolderNameAsync(second.Id, "raja kumar_2", default)).Status);
        Assert.Contains((await apps.ListAsync(default)), i => i.Id == first.Id && i.ApplicantName == "Raja Kumar_2");
        // A taken name: "check" only says so; "number" adds a number (skipping names that exist on the shop PC);
        // "replace" takes the name over and the other application goes back to its automatic name.
        Assert.Equal(ResultStatus.Conflict, (await apps.SetFolderNameAsync(second.Id, "Raja Kumar_2", default, "check")).Status);
        var numbered = await apps.SetFolderNameAsync(second.Id, "Raja Kumar_2", default, "number", ["Raja Kumar_2 2"]);
        Assert.Equal("Raja Kumar_2 3", numbered.Value!.FolderName);
        var replaced = await apps.SetFolderNameAsync(second.Id, "Raja Kumar_2", default, "replace");
        Assert.Equal("Raja Kumar_2", replaced.Value!.FolderName);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_PRT_", (await apps.GetAsync(first.Id, default)).Value!.FolderName!);

        var reset = await apps.SetFolderNameAsync(first.Id, "", default);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}_PRT_[0-9a-f]{8}$", reset.Value!.FolderName!);   // the automatic name again
    }

    [Fact]
    public async Task A_print_application_can_be_set_Complete_and_the_list_shows_it()
    {
        var (db, _) = await Setup();
        await using var _ = db;
        var services = new ServiceAvailabilityService(db, new ServiceContentService(db));
        await services.SetActiveAsync("PRT", true, _host.UserId, default);
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(null), new AadhaarSecureQrDecoder(), _host.Storage);
        var apps = new ApplicationService(db, services, intake, _host.Store, _host.Storage);
        var created = (await apps.CreateAsync(new CreateApplicationRequest("PRT", new Dictionary<string, string>()), _host.UserId, default)).Value!;
        Assert.Equal(PortalStage.None, created.PortalStage);

        var done = await apps.SetStageAsync(created.Id, new SetStageRequest(PortalStage.Complete, "Printed"), _host.UserId, default);

        Assert.Equal(ResultStatus.Success, done.Status);
        Assert.Equal(PortalStage.Complete, done.Value!.PortalStage);
        Assert.Equal(PortalStage.Complete, (await apps.ListAsync(default)).Single(i => i.Id == created.Id).PortalStage);
    }

    private static byte[] Png()
    {
        using var bmp = new SKBitmap(200, 120);
        using (var c = new SKCanvas(bmp)) c.Clear(SKColors.White);
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static readonly Dictionary<string, string> Salaried = new() { ["occupation"] = "salaried" };

    [Fact]
    public async Task Slots_follow_answers_and_front_and_back()
    {
        var (db, apps) = await Setup();
        await using var _ = db;

        var created = await apps.CreateAsync(new CreateApplicationRequest("REV-103", Salaried), _host.UserId, default);

        Assert.Equal(ResultStatus.Success, created.Status);
        var a = created.Value!;
        Assert.Equal(JobStatus.Draft, a.Status);
        // Aadhaar and ration card are two-sided: Front + Back slots each.
        Assert.Equal([DocumentSide.Front, DocumentSide.Back], a.Slots.Where(s => s.DocumentKey == "aadhaar").Select(s => s.Side));
        Assert.Equal([DocumentSide.Front, DocumentSide.Back], a.Slots.Where(s => s.DocumentKey == "ration_card").Select(s => s.Side));
        Assert.Contains(a.Slots, s => s.DocumentKey == "salary_certificate" && s.Side == DocumentSide.Single);
        Assert.DoesNotContain(a.Slots, s => s.DocumentKey == "land_records");
        Assert.Equal(0, a.RequiredUploaded);
    }

    [Fact]
    public async Task Questions_must_be_answered_and_service_must_be_active()
    {
        var (db, apps) = await Setup();
        await using var _ = db;
        var unanswered = await apps.CreateAsync(new CreateApplicationRequest("REV-103", new Dictionary<string, string>()), _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, unanswered.Status);
        Assert.Contains("occupation", unanswered.FieldErrors!.Keys);

        var inactive = await apps.CreateAsync(new CreateApplicationRequest("REV-101", new Dictionary<string, string>()), _host.UserId, default);
        Assert.Equal(ResultStatus.NotFound, inactive.Status);
    }

    [Fact]
    public async Task Uploading_every_required_slot_makes_documents_ready_and_replace_removes_old_file()
    {
        var (db, apps) = await Setup(ocrText: "nothing useful");
        await using var _ = db;
        var a = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", Salaried), _host.UserId, default)).Value!;

        var early = await apps.CompleteDocumentsAsync(a.Id, _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, early.Status);   // nothing uploaded yet
        Assert.Contains("Still to upload", early.Error);

        foreach (var slot in a.Slots.Where(s => !s.Optional))
        {
            var r = slot.DocumentKey == "salary_certificate"
                ? await apps.UploadAsync(a.Id, slot.DocumentKey, slot.Side, [0x25, 0x50, 0x44, 0x46], "salary.pdf", "application/pdf", _host.UserId, default)
                : await apps.UploadAsync(a.Id, slot.DocumentKey, slot.Side, Png(), $"{slot.DocumentKey}-{slot.Side}.png", "image/png", _host.UserId, default);
            Assert.Equal(ResultStatus.Success, r.Status);
        }

        var done = (await apps.GetAsync(a.Id, default)).Value!;
        Assert.Equal(JobStatus.DocumentsReady, done.Status);
        Assert.Equal(done.RequiredSlots, done.RequiredUploaded);
        // "Read (OCR)" is off for a salary certificate (only ID cards are read by default): stored, not read.
        Assert.Empty(done.Slots.Single(s => s.DocumentKey == "salary_certificate").Upload!.Warnings);
        Assert.False(done.Slots.Single(s => s.DocumentKey == "salary_certificate").Ocr);
        Assert.True(done.Slots.First(s => s.DocumentKey == "aadhaar").Ocr);
        // Photo is stored without reading: no "could not tell which card" warning.
        Assert.Empty(done.Slots.Single(s => s.DocumentKey == "photo").Upload!.Warnings);
        // Attached files are kept for the retention period, not the 1-day unsaved limit.
        Assert.All(await db.CustomerDocuments.ToListAsync(), d => Assert.True(d.DeleteAfter > DateTimeOffset.UtcNow.AddDays(80)));

        // Replacing a file deletes the old one; removing a required file goes back to Draft.
        var filesBefore = Directory.GetFiles(Path.Combine(_host.Root, "documents")).Length;
        await apps.UploadAsync(a.Id, "photo", DocumentSide.Single, Png(), "new.png", "image/png", _host.UserId, default);
        Assert.Equal(filesBefore, Directory.GetFiles(Path.Combine(_host.Root, "documents")).Length);

        // Step 1 is done only when the operator presses Complete (all uploaded).
        Assert.False(done.DocumentsCompleted);
        // Complete does not need the mobile number (the CAN step may still provide it; step 4 asks if not).
        var completed = await apps.CompleteDocumentsAsync(a.Id, _host.UserId, default);
        Assert.True(completed.Value!.DocumentsCompleted);
        Assert.Null(completed.Value.Mobile);
        Assert.Equal("9876543210", (await apps.SetMobileAsync(a.Id, "+91 98765 43210", default)).Value!.Mobile);
        // e-Sevai's number (read from the CAN list or the service form) wins; a masked one is ignored.
        await apps.MobileFromPortalAsync(a.Id, "XXXXXX3210", default);
        Assert.Equal("9876543210", (await apps.GetAsync(a.Id, default)).Value!.Mobile);
        await apps.MobileFromPortalAsync(a.Id, "9943135008", default);
        Assert.Equal("9943135008", (await apps.GetAsync(a.Id, default)).Value!.Mobile);
        Assert.Equal("9943135008", (await apps.ApplicantValuesAsync(a.Id, _host.UserId, default)).Value![CanonicalKeys.Mobile]);

        // The e-Sevai status: moved on by the steps, set by hand, Complete once printed (then fixed).
        Assert.Equal(PortalStage.None, completed.Value!.PortalStage);
        await apps.SaveCanAsync(a.Id, "1330000000999", default);
        Assert.Equal(PortalStage.CanRegistered, (await apps.GetAsync(a.Id, default)).Value!.PortalStage);
        Assert.Equal(ResultStatus.ValidationFailed, (await apps.PrintedAsync(a.Id, _host.UserId, default)).Status);   // not paid yet
        await apps.AdvanceStageAsync(a.Id, PortalStage.ServiceApplied, default);
        await apps.AdvanceStageAsync(a.Id, PortalStage.CanRegistered, default);   // never back by itself
        Assert.Equal(PortalStage.ServiceApplied, (await apps.GetAsync(a.Id, default)).Value!.PortalStage);
        var byHand = await apps.SetStageAsync(a.Id, new SetStageRequest(PortalStage.PaymentMade, "paid on e-Sevai by hand"), _host.UserId, default);
        Assert.Equal(PortalStage.PaymentMade, byHand.Value!.PortalStage);
        Assert.Equal(PortalStage.Complete, (await apps.PrintedAsync(a.Id, _host.UserId, default)).Value!.PortalStage);
        Assert.Equal(ResultStatus.ValidationFailed,
            (await apps.SetStageAsync(a.Id, new SetStageRequest(PortalStage.ServiceApplied, null), _host.UserId, default)).Status);

        var removed = await apps.RemoveAsync(a.Id, "photo", DocumentSide.Single, default);
        Assert.Equal(JobStatus.Draft, removed.Value!.Status);
        Assert.Equal(filesBefore - 1, Directory.GetFiles(Path.Combine(_host.Root, "documents")).Length);

        // Deleted (after the app's two confirmations): gone from the database; on a shop PC the
        // pictures are kept (only the VPS server deletes its own copies).
        var filesKept = Directory.GetFiles(Path.Combine(_host.Root, "documents")).Length;
        Assert.Equal(ResultStatus.Success, (await apps.DeleteAsync(a.Id, _host.UserId, default)).Status);
        Assert.Equal(ResultStatus.NotFound, (await apps.GetAsync(a.Id, default)).Status);
        Assert.Empty(await db.JobDocuments.Where(d => d.JobId == a.Id).ToListAsync());
        Assert.Equal(filesKept, Directory.GetFiles(Path.Combine(_host.Root, "documents")).Length);
        Assert.Contains(await db.AuditEntries.ToListAsync(), e => e.Action == "application.deleted");
    }

    [Fact]
    public async Task Uploads_are_copied_to_the_application_folder_and_resume_from_it()
    {
        var (db, apps) = await Setup();
        await using var _ = db;
        var a = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", Salaried), _host.UserId, default)).Value!;
        var up = (await apps.UploadAsync(a.Id, "photo", DocumentSide.Single, Png(), "p.png", "image/png", _host.UserId, default))
            .Value!.Slots.Single(s => s.DocumentKey == "photo").Upload!;
        var aadhaar = (await apps.UploadAsync(a.Id, "aadhaar", DocumentSide.Front, Png(), "a.png", "image/png", _host.UserId, default)).Value!;

        // One folder per application, a plain file per slot (opens in Explorer).
        var folder = aadhaar.FolderPath!;
        Assert.StartsWith(Path.Combine(_host.Root, "applications"), folder);
        Assert.Contains("REV-103", Path.GetFileName(folder));
        Assert.True(File.Exists(Path.Combine(folder, "photo.png")));
        Assert.True(File.Exists(Path.Combine(folder, "aadhaar-front.png")));
        Assert.Equal(Png(), await File.ReadAllBytesAsync(Path.Combine(folder, "photo.png")));

        // The encrypted copy is gone (retention): the image still opens from the folder.
        foreach (var f in Directory.GetFiles(Path.Combine(_host.Root, "documents"))) File.Delete(f);
        var file = await apps.GetFileAsync(a.Id, up.Id, _host.UserId, default);
        Assert.Equal(ResultStatus.Success, file.Status);
        Assert.Equal("image/png", file.Value.ContentType);
        Assert.Equal(Png(), file.Value.Content);

        // Removing an upload removes its copy.
        await apps.RemoveAsync(a.Id, "photo", DocumentSide.Single, default);
        Assert.False(File.Exists(Path.Combine(folder, "photo.png")));
        Assert.True(File.Exists(Path.Combine(folder, "aadhaar-front.png")));
    }

    [Fact]
    public async Task Upload_into_a_slot_the_application_does_not_have_is_refused()
    {
        var (db, apps) = await Setup();
        await using var _ = db;
        var a = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", Salaried), _host.UserId, default)).Value!;
        var r = await apps.UploadAsync(a.Id, "land_records", DocumentSide.Single, Png(), "x.png", "image/png", _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, r.Status);
        var side = await apps.UploadAsync(a.Id, "aadhaar", DocumentSide.Single, Png(), "x.png", "image/png", _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, side.Status);
    }
}

public class DocumentStageTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Self_declaration_is_asked_before_payment_not_at_the_start()
    {
        await using var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var services = new ServiceAvailabilityService(db, content);
        await services.SetActiveAsync("REV-103", true, _host.UserId, default);
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(null), new AadhaarSecureQrDecoder(), _host.Storage);
        var apps = new ApplicationService(db, services, intake, _host.Store, _host.Storage);

        var a = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", new Dictionary<string, string> { ["occupation"] = "salaried" }),
            _host.UserId, default)).Value!;

        var declaration = a.Slots.Single(s => s.DocumentKey == "self_declaration");
        Assert.Equal(DocumentStages.BeforePayment, declaration.Stage);
        Assert.Equal(6, a.RequiredSlots);   // Aadhaar F/B, photo, salary certificate, ration card F/B

        // Uploading everything except the declaration is enough to be ready for filling.
        foreach (var slot in a.Slots.Where(s => !s.Optional && s.Stage == DocumentStages.Start))
            await apps.UploadAsync(a.Id, slot.DocumentKey, slot.Side, [0x25, 0x50, 0x44, 0x46], "x.pdf", "application/pdf", _host.UserId, default);
        Assert.Equal(JobStatus.DocumentsReady, (await apps.GetAsync(a.Id, default)).Value!.Status);
    }
}

public class UploadCorrectionTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Operator_corrections_replace_read_values_and_ocr_text_is_kept()
    {
        await using var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var services = new ServiceAvailabilityService(db, content);
        await services.SetActiveAsync("REV-103", true, _host.UserId, default);
        var ocrText = "INCOME TAX DEPARTMENT GOVT. OF INDIA\nABCPK1234F\nName\nRAJA KUMAR\nFather's Name\nMURUGAN\n15/08/1992";
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(ocrText), new AadhaarSecureQrDecoder(), _host.Storage);
        var apps = new ApplicationService(db, services, intake, _host.Store, _host.Storage);
        var a = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", new Dictionary<string, string> { ["occupation"] = "salaried" }),
            _host.UserId, default)).Value!;
        // The admin switched on "Read (OCR)" for the salary certificate.
        foreach (var row in db.ServiceDocuments.Where(d => d.Key == "salary_certificate")) row.Ocr = true;
        await db.SaveChangesAsync();

        using var bmp = new SKBitmap(200, 120);
        using (var c = new SKCanvas(bmp)) c.Clear(SKColors.White);
        var png = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100).ToArray();
        var up = (await apps.UploadAsync(a.Id, "salary_certificate", DocumentSide.Single, png, "pan.png", "image/png", _host.UserId, default))
            .Value!.Slots.Single(s => s.DocumentKey == "salary_certificate").Upload!;

        Assert.Contains("ABCPK1234F", up.OcrText);                         // text kept for checking
        Assert.Equal("RAJA KUMAR", up.Fields.Single(f => f.Key == "name.en").Value);

        var corrected = await apps.CorrectFieldsAsync(a.Id, up.Id, new CorrectFieldsRequest(
        [
            new("name.en", "RAJA KUMAR S"),       // corrected
            new("pan", "ABCPK1234F"),             // unchanged: keeps OCR source
            new("father.name.en", ""),            // cleared: removed
            new("mobile", "9876543210"),          // added
        ]), _host.UserId, default);

        var fields = corrected.Value!.Slots.Single(s => s.DocumentKey == "salary_certificate").Upload!.Fields.ToDictionary(f => f.Key);
        Assert.Equal(("RAJA KUMAR S", FieldSource.Operator), (fields["name.en"].Value, fields["name.en"].Source));
        Assert.Equal(FieldSource.Ocr, fields["pan"].Source);
        Assert.False(fields.ContainsKey("father.name.en"));
        Assert.Equal("9876543210", fields["mobile"].Value);

        var bad = await apps.CorrectFieldsAsync(a.Id, up.Id, new CorrectFieldsRequest([new("aadhaar.number", "234567890123"), new("nope", "x")]), _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, bad.Status);
    }
}

public class UploadAadhaarTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Full_aadhaar_typed_in_check_and_correct_is_encrypted_used_and_shown_only_with_a_reason()
    {
        await using var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var services = new ServiceAvailabilityService(db, content);
        await services.SetActiveAsync("REV-103", true, _host.UserId, default);
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(null), new AadhaarSecureQrDecoder(), _host.Storage);
        var apps = new ApplicationService(db, services, intake, _host.Store, _host.Storage);
        var a = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", new Dictionary<string, string> { ["occupation"] = "salaried" }),
            _host.UserId, default)).Value!;
        using var bmp = new SKBitmap(200, 120);
        using (var c = new SKCanvas(bmp)) c.Clear(SKColors.White);
        var png = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100).ToArray();
        var aadhaarUp = (await apps.UploadAsync(a.Id, "aadhaar", DocumentSide.Front, png, "a.png", "image/png", _host.UserId, default))
            .Value!.Slots.Single(s => s.DocumentKey == "aadhaar" && s.Side == DocumentSide.Front).Upload!;
        var photoUp = (await apps.UploadAsync(a.Id, "photo", DocumentSide.Single, png, "p.png", "image/png", _host.UserId, default))
            .Value!.Slots.Single(s => s.DocumentKey == "photo").Upload!;
        Assert.False(aadhaarUp.FullAadhaarKnown);

        var number = TestHost.MakeAadhaar("23456789012");
        var saved = (await apps.CorrectFieldsAsync(a.Id, aadhaarUp.Id, new CorrectFieldsRequest([], number), _host.UserId, default)).Value!;

        var up = saved.Slots.Single(s => s.DocumentKey == "aadhaar" && s.Side == DocumentSide.Front).Upload!;
        Assert.True(up.FullAadhaarKnown);
        Assert.Equal($"XXXX XXXX {number[^4..]}", up.AadhaarMasked);
        Assert.DoesNotContain(up.Fields, f => f.Key == "aadhaar.last4");              // the number has its own box
        Assert.True(saved.FullAadhaarKnown);                                           // the CAN search can use it now
        Assert.Equal(number, (await apps.AadhaarForCanSearchAsync(a.Id, null, _host.UserId, default)).Value);

        Assert.Equal(ResultStatus.ValidationFailed, (await apps.RevealUploadAadhaarAsync(a.Id, up.Id, "", _host.UserId, default)).Status);
        Assert.Equal(number, (await apps.RevealUploadAadhaarAsync(a.Id, up.Id, "check the card", _host.UserId, default)).Value!.AadhaarNumber);
        Assert.Contains(await db.AuditEntries.ToListAsync(), x => x.Action == "aadhaar.revealed" && x.Note!.Contains("check the card"));

        // Wrong number, or an upload that is not an Aadhaar, is refused.
        var bad = number[..11] + (char)('0' + (number[11] - '0' + 1) % 10);
        Assert.Equal(ResultStatus.ValidationFailed, (await apps.CorrectFieldsAsync(a.Id, up.Id, new CorrectFieldsRequest([], bad), _host.UserId, default)).Status);
        Assert.Equal(ResultStatus.ValidationFailed, (await apps.CorrectFieldsAsync(a.Id, photoUp.Id, new CorrectFieldsRequest([], number), _host.UserId, default)).Status);
    }
}
