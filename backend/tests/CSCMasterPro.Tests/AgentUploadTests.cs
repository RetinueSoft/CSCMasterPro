using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Services;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Tests;

/// Uploads through the Shop Agent: the image stays on the shop PC; only the path and the
/// details read come to the server.
public class AgentUploadTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    private sealed class FakeAgent : IShopAgent
    {
        public bool Online = true;
        public AgentReading Next = null!;
        public AgentPickRequest? LastPick;
        public AgentViewRequest? LastView;
        public List<string> Deleted = [];
        public Guid Id = Guid.NewGuid();
        public Dictionary<Guid, FakeAgent> Others = [];
        public AgentStatus Status => new(Online, "SHOP-PC", @"D:\CSC Applications", true, Version, DateTimeOffset.UtcNow, Id: Id, Label: "Counter 1");
        public IShopAgent ForAgent(Guid agentId) => agentId == Id ? this : Others.GetValueOrDefault(agentId) ?? new FakeAgent { Online = false, Id = agentId };
        public Task<AgentReading> PickAndReadAsync(AgentPickRequest request, CancellationToken ct) { LastPick = request; return Task.FromResult(Next); }
        public string Version = "0.1.0";
        public List<AgentSaveRequest> Saved = [];
        public bool SaveFails;
        public Task<string?> SaveAsync(AgentSaveRequest request, CancellationToken ct)
        { if (SaveFails) return Task.FromResult<string?>(null); Saved.Add(request); return Task.FromResult<string?>($@"D:\CSC Applications\{request.Folder}\{request.FileBaseName}.jpg"); }
        public Task ViewAsync(AgentViewRequest request, CancellationToken ct) { LastView = request; return Task.CompletedTask; }
        public Task DeleteAsync(string path, CancellationToken ct) { Deleted.Add(path); return Task.CompletedTask; }
        public Task<AgentInfo> SetFolderAsync(string folder, CancellationToken ct) => Task.FromResult(new AgentInfo("SHOP-PC", folder, true, "0.1.0"));
    }

    private async Task<(CscDbContext Db, ApplicationService Apps, FakeAgent Agent, ApplicationDto App)> Setup()
    {
        var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var services = new ServiceAvailabilityService(db, content);
        await services.SetActiveAsync("REV-103", true, _host.UserId, default);
        var intake = new DocumentIntakeService(db, _host.Store, new FakeOcr(null), new AadhaarSecureQrDecoder(), _host.Storage);
        var agent = new FakeAgent();
        var apps = new ApplicationService(db, services, intake, _host.Store, _host.Storage, agent: agent);
        var app = (await apps.CreateAsync(new CreateApplicationRequest("REV-103", new Dictionary<string, string> { ["occupation"] = "salaried" }),
            _host.UserId, default)).Value!;
        return (db, apps, agent, app);
    }

    private static byte[] BigPicture()
    {
        using var bitmap = new SkiaSharp.SKBitmap(3000, 2200);
        var random = new Random(1);
        for (var x = 0; x < 3000; x += 3)
            for (var y = 0; y < 2200; y += 3)
                bitmap.SetPixel(x, y, new SkiaSharp.SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        return image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 95).ToArray();
    }

    [Fact]
    public async Task A_browser_upload_goes_full_to_the_shop_pc_and_the_server_keeps_it_compressed()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        agent.Version = "0.2.6";
        var picture = BigPicture();

        var r = await apps.UploadAsync(a.Id, "photo", DocumentSide.Single, picture, "photo.jpg", "image/jpeg", _host.UserId, default);

        Assert.Equal(ResultStatus.Success, r.Status);
        var sent = Assert.Single(agent.Saved);
        Assert.Equal("photo", sent.FileBaseName);
        Assert.Equal(picture.Length, sent.Content.Length);
        var stored = await db.CustomerDocuments.SingleAsync();
        Assert.Equal(agent.Id, stored.AgentId);
        // The app shows the folder on the shop PC, not the server's.
        Assert.Equal($@"D:\CSC Applications\{r.Value!.FolderName}", Assert.Single(r.Value.ShopPcFolders!).Path);
        var up = r.Value!.Slots.Single(s => s.DocumentKey == "photo").Upload!;
        var kept = (await apps.GetFileAsync(a.Id, up.Id, _host.UserId, default)).Value.Content;
        Assert.True(kept.Length < picture.Length / 2);
        using var small = SkiaSharp.SKBitmap.Decode(kept);
        Assert.Equal(ImageTools.ServerCopySide, small.Width);

        // The copy expires; the record and the path on the shop PC stay.
        await RetentionWorker.DeleteExpiredAsync(db, _host.Store, DateTimeOffset.UtcNow.AddDays(400), default);
        stored = await db.CustomerDocuments.SingleAsync();
        Assert.Equal("", stored.StoredFileName);
        Assert.NotNull(stored.LocalPath);
    }

    [Fact]
    public async Task An_upload_made_without_an_agent_is_sent_to_the_shop_pc_when_one_connects()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        agent.Version = "0.2.6";
        agent.Online = false;
        await apps.UploadAsync(a.Id, "photo", DocumentSide.Single, BigPicture(), "photo.jpg", "image/jpeg", _host.UserId, default);
        Assert.Null((await db.CustomerDocuments.SingleAsync()).LocalPath);

        agent.Online = true;
        // The PC could not write it: the server's picture stays as it is, to be sent again.
        var before = (await db.CustomerDocuments.SingleAsync()).StoredFileName;
        agent.SaveFails = true;
        Assert.Equal(0, await apps.SendToShopPcAsync(agent, default));
        Assert.Equal(before, (await db.CustomerDocuments.SingleAsync()).StoredFileName);
        Assert.NotNull(await _host.Store.ReadFileAsync(before, default));
        agent.SaveFails = false;
        Assert.Equal(1, await apps.SendToShopPcAsync(agent, default));
        Assert.NotNull((await db.CustomerDocuments.SingleAsync()).LocalPath);
        Assert.Equal(0, await apps.SendToShopPcAsync(agent, default));
    }

    [Fact]
    public async Task A_file_picked_on_the_shop_pc_leaves_its_compressed_copy_on_the_server()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        var copy = ImageTools.ServerCopy(BigPicture()).Content;
        agent.Next = new AgentReading(false, @"D:\x\photo.png", "p.png", "image/png", DocumentType.Other, [], [], null, null, null, Copy: copy);

        var up = (await apps.UploadFromAgentAsync(a.Id, "photo", DocumentSide.Single, _host.UserId, default)).Value!
            .Slots.Single(s => s.DocumentKey == "photo").Upload!;

        Assert.False(up.OnShopPc);   // the server has a copy to show
        Assert.Equal(copy, (await apps.GetFileAsync(a.Id, up.Id, _host.UserId, default)).Value.Content);
        Assert.Equal(@"D:\x\photo.png", (await db.CustomerDocuments.SingleAsync()).LocalPath);
    }

    [Fact]
    public async Task A_picture_the_browser_already_saved_on_the_pc_is_not_sent_there_again()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        agent.Version = "0.2.6";
        const string path = @"D:\CSC Applications\x\photo.jpg";

        await apps.UploadAsync(a.Id, "photo", DocumentSide.Single, BigPicture(), "photo.jpg", "image/jpeg", _host.UserId, default, path);

        Assert.Empty(agent.Saved);   // sending the smaller one would replace the full picture there
        var stored = await db.CustomerDocuments.SingleAsync();
        Assert.Equal((path, agent.Id), (stored.LocalPath, stored.AgentId!.Value));
        Assert.Equal(0, await apps.SendToShopPcAsync(agent, default));
    }

    private static ExtractedField F(string key, string value) => new(key, value, FieldSource.Ocr, 0.8f);

    [Fact]
    public async Task Aadhaar_picked_on_the_shop_pc_keeps_only_the_path_and_the_details()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        var number = TestHost.MakeAadhaar("23456789012");
        var path = @"D:\CSC Applications\x\aadhaar-front.jpg";
        agent.Next = new AgentReading(false, path, "WhatsApp Image.jpeg", "image/jpeg", DocumentType.AadhaarCard,
            [F("name.en", "Raja Kumar"), F("dob", "1992-08-15"), F("father.name.en", "Murugan")], [], "Raja Kumar", number, "XXXX XXXX " + number[^4..]);

        var r = await apps.UploadFromAgentAsync(a.Id, "aadhaar", DocumentSide.Front, _host.UserId, default);

        Assert.Equal(ResultStatus.Success, r.Status);
        Assert.Equal("aadhaar-front", agent.LastPick!.FileBaseName);
        Assert.StartsWith(a.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd") + "_REV-103_", agent.LastPick.Folder);
        Assert.Equal(DocumentType.AadhaarCard, agent.LastPick.ExpectedCard);
        var up = r.Value!.Slots.Single(s => s.DocumentKey == "aadhaar" && s.Side == DocumentSide.Front).Upload!;
        Assert.True(up.OnShopPc);
        Assert.Equal(["name.en", "dob"], up.Fields.Select(f => f.Key));        // front-side Aadhaar details only
        Assert.True(r.Value.FullAadhaarKnown);
        Assert.Equal(number, (await apps.AadhaarForCanSearchAsync(a.Id, null, _host.UserId, default)).Value);

        // No image on the server: the row holds the path and the encrypted number only.
        var stored = await db.CustomerDocuments.SingleAsync();
        Assert.Equal(("", path), (stored.StoredFileName, stored.LocalPath));
        Assert.Null(stored.DeleteAfter);
        Assert.Empty(Directory.GetFiles(Path.Combine(_host.Root, "documents")));
        Assert.Equal(ResultStatus.ValidationFailed, (await apps.GetFileAsync(a.Id, up.Id, _host.UserId, default)).Status);

        // View opens the agent's window; Remove deletes the file on the shop PC.
        Assert.Equal(ResultStatus.Success, (await apps.ViewOnAgentAsync(a.Id, up.Id, default)).Status);
        Assert.Equal((path, true), (agent.LastView!.Path, agent.LastView.CanRead));
        await apps.RemoveAsync(a.Id, "aadhaar", DocumentSide.Front, default);
        Assert.Equal([path], agent.Deleted);
        Assert.Empty(await db.CustomerDocuments.ToListAsync());
    }

    [Fact]
    public async Task Closing_the_dialog_changes_nothing_and_an_offline_agent_is_reported()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        agent.Next = new AgentReading(true, null, null, null, DocumentType.Unknown, [], [], null, null, null);
        var r = await apps.UploadFromAgentAsync(a.Id, "photo", DocumentSide.Single, _host.UserId, default);
        Assert.Equal(ResultStatus.Success, r.Status);
        Assert.Null(r.Value!.Slots.Single(s => s.DocumentKey == "photo").Upload);

        agent.Online = false;
        var offline = await apps.UploadFromAgentAsync(a.Id, "photo", DocumentSide.Single, _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, offline.Status);
        Assert.Contains("Shop Agent", offline.Error);
    }

    [Fact]
    public async Task Read_again_in_the_agent_keeps_typed_details()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        const string path = @"D:\x\aadhaar-back.jpg";
        agent.Next = new AgentReading(false, path, "b.jpg", "image/jpeg", DocumentType.AadhaarCard,
            [F("address.door", "12")], [], null, null, null);
        var up = (await apps.UploadFromAgentAsync(a.Id, "aadhaar", DocumentSide.Back, _host.UserId, default)).Value!
            .Slots.Single(s => s.DocumentKey == "aadhaar" && s.Side == DocumentSide.Back).Upload!;
        await apps.CorrectFieldsAsync(a.Id, up.Id, new CorrectFieldsRequest([new("address.door", "12A")]), _host.UserId, default);

        var reread = new AgentReading(false, path, "b.jpg", "image/jpeg", DocumentType.AadhaarCard,
            [F("address.door", "12"), F("address.district", "Salem"), F("name.en", "Front only")], [], "text", null, null);
        Assert.Equal(ResultStatus.Success, (await apps.ApplyAgentRereadAsync(a.Id, up.Id, reread, default)).Status);

        var after = (await apps.GetAsync(a.Id, default)).Value!.Slots.Single(s => s.DocumentKey == "aadhaar" && s.Side == DocumentSide.Back).Upload!;
        var f = after.Fields.ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal("12A", f["address.door"]);            // typed wins
        Assert.Equal("Salem", f["address.district"]);
        Assert.False(f.ContainsKey("name.en"));            // back side keeps the address only
        Assert.Equal("text", after.OcrText);
    }

    [Fact]
    public async Task Applicant_details_for_portal_forms_come_from_all_uploads_typed_first()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        var number = TestHost.MakeAadhaar("23456789012");
        agent.Next = new AgentReading(false, @"D:\x\aadhaar-front.jpg", "f.jpg", "image/jpeg", DocumentType.AadhaarCard,
            [F("name.en", "Ravi Kumar"), F("dob", "1992-08-15")], [], null, number, null);
        var front = (await apps.UploadFromAgentAsync(a.Id, "aadhaar", DocumentSide.Front, _host.UserId, default)).Value!
            .Slots.Single(s => s.DocumentKey == "aadhaar" && s.Side == DocumentSide.Front).Upload!;
        agent.Next = new AgentReading(false, @"D:\x\aadhaar-back.jpg", "b.jpg", "image/jpeg", DocumentType.AadhaarCard,
            [F("address.district", "Salem"), F("address.pincode", "636001")], [], null, null, null);
        await apps.UploadFromAgentAsync(a.Id, "aadhaar", DocumentSide.Back, _host.UserId, default);
        // The operator corrects the name and adds the mobile on the front.
        await apps.CorrectFieldsAsync(a.Id, front.Id, new CorrectFieldsRequest(
            [new("name.en", "Ravi Kumar S"), new("dob", "1992-08-15"), new("mobile", "9876543210")]), _host.UserId, default);

        var values = (await apps.ApplicantValuesAsync(a.Id, _host.UserId, default)).Value!;

        Assert.Equal("Ravi Kumar S", values["name.en"]);
        Assert.Equal("9876543210", values["mobile"]);
        Assert.Equal(("Salem", "636001"), (values["address.district"], values["address.pincode"]));
        Assert.Equal(number, values["aadhaar.number"]);
        Assert.Contains(await db.AuditEntries.ToListAsync(), e => e.Action == "aadhaar.used_for_can_search");
    }

    [Fact]
    public async Task Agent_key_is_checked_by_its_hash()
    {
        await using var db = _host.NewDb();
        var keys = new AgentKeys(db);
        Assert.False(await keys.IsValidAsync("anything", default));
        var key = await keys.CreateAsync(_host.UserId, default);
        Assert.True(await keys.IsValidAsync(key, default));
        Assert.False(await keys.IsValidAsync(key + "x", default));
        Assert.DoesNotContain(key, (await db.AppSettings.SingleAsync()).Value);
        var newer = await keys.CreateAsync(_host.UserId, default);
        Assert.False(await keys.IsValidAsync(key, default));               // old key stops working
        Assert.True(await keys.IsValidAsync(newer, default));
    }

    [Fact]
    public async Task An_upload_remembers_which_pc_keeps_it_and_other_pcs_cannot_open_or_delete_it()
    {
        var (db, apps, agent, a) = await Setup();
        await using var _ = db;
        agent.Next = new AgentReading(false, @"D:\CSC Applications\x\aadhaar-front.jpg", "front.jpg", "image/jpeg", DocumentType.AadhaarCard, [], [], null, null, null);
        await apps.UploadFromAgentAsync(a.Id, "aadhaar", DocumentSide.Front, _host.UserId, default);
        var stored = await db.CustomerDocuments.SingleAsync();
        Assert.Equal(agent.Id, stored.AgentId);                          // the owning PC

        var doc = await db.JobDocuments.SingleAsync();
        Assert.Equal(Domain.Common.ResultStatus.Success, (await apps.ViewOnAgentAsync(a.Id, doc.Id, default)).Status);   // its own PC

        // The same application opened on another PC (another agent id): refused, nothing is sent to that PC.
        stored.AgentId = Guid.NewGuid();
        await db.SaveChangesAsync();
        agent.LastView = null;
        var other = await apps.ViewOnAgentAsync(a.Id, doc.Id, default);
        Assert.Equal(Domain.Common.ResultStatus.ValidationFailed, other.Status);
        Assert.Contains("another shop PC", other.Error);
        Assert.Null(agent.LastView);
    }
}
