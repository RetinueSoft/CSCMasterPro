using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Tests;

/// The service setup of a shop PC carried to the server: export-services / import-services.
public class ServiceSetupTransferTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static async Task<CscDbContext> NewServerDb(TestHost host, bool withAdmin = true)
    {
        var db = host.NewDb();
        var setup = new FirstStartService(db, new ServiceContentService(db));
        await setup.SeedReferenceDataAsync(CancellationToken.None);
        if (withAdmin) await setup.CreateFirstAdminAsync("9943135008", "a-long-test-password", CancellationToken.None);
        return db;
    }

    /// A shop PC's setup: one service on, its documents edited, one question added.
    private static async Task<ServiceSetupFile> ShopPcExport()
    {
        using var pc = new TestHost();
        await using var db = await NewServerDb(pc);
        var content = new ServiceContentService(db);
        var key = ServiceCatalog.All[0].Key;
        var current = (await content.GetForEditAsync(key, CancellationToken.None)).Value!;
        var documents = current.Documents.Select((d, i) => i == 0 ? d with { Name = "Edited on the PC", Optional = true } : d)
            .Append(new DocumentRequirement("pc_extra", "Needed when yes", WhenQuestion: "pc_question", WhenAnswers: ["yes"])).ToList();
        var questions = current.Questions.Append(new ServiceQuestion("pc_question", "Added on the PC?",
            [new AnswerOption("yes", "Yes"), new AnswerOption("no", "No")])).ToList();
        var saved = await content.SaveAsync(key, new ServiceContentSaveRequest(true, questions, documents), pc.UserId, CancellationToken.None);
        Assert.True(saved.Status == ResultStatus.Success, string.Join("; ", saved.FieldErrors ?? new Dictionary<string, string>()));
        await new ServiceAvailabilityService(db, content).SetActiveAsync(key, true, pc.UserId, CancellationToken.None);

        // Through JSON, as in the file.
        var file = await new ServiceSetupTransferService(db, content).ExportAsync(CancellationToken.None);
        return JsonSerializer.Deserialize<ServiceSetupFile>(JsonSerializer.Serialize(file, Json), Json)!;
    }

    [Fact]
    public async Task Import_on_the_server_gives_the_same_setup_as_the_shop_pc()
    {
        var file = await ShopPcExport();
        var key = ServiceCatalog.All[0].Key;

        using var server = new TestHost();
        await using var db = await NewServerDb(server);
        var content = new ServiceContentService(db);
        var result = await new ServiceSetupTransferService(db, content).ImportAsFirstAdminAsync(file, CancellationToken.None);

        Assert.Equal(ResultStatus.Success, result.Status);
        Assert.Equal(ServiceCatalog.All.Count, result.Value!.Services);
        Assert.Equal([ServiceCatalog.All[0].Code], result.Value.Codes);

        var setting = await db.ServiceSettings.SingleAsync(s => s.ServiceKey == key);
        Assert.True(setting.IsActive);
        Assert.True(setting.IsVerified);
        Assert.Equal(1, await db.ServiceSettings.CountAsync(s => s.IsActive));
        var (questions, documents) = await content.LoadAsync(key, CancellationToken.None);
        Assert.Equal("Edited on the PC", documents[0].Name);
        Assert.True(documents[0].Optional);
        Assert.Contains(questions, q => q.Key == "pc_question");
        Assert.Contains(documents, d => d.Key == "pc_extra" && d.WhenQuestion == "pc_question");
        Assert.Equal(file.Services.Sum(s => s.Documents.Count), await db.ServiceDocuments.CountAsync());

        // Only the service setup came over, plus one audit line for the import.
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Equal(0, await db.Customers.CountAsync());
        Assert.Equal(0, await db.Jobs.CountAsync());
        var audit = Assert.Single(await db.AuditEntries.ToListAsync());
        Assert.Equal(AuditActions.ServiceSetupImported, audit.Action);

        // Importing again gives the same result (no duplicates).
        await new ServiceSetupTransferService(db, content).ImportAsFirstAdminAsync(file, CancellationToken.None);
        Assert.Equal(file.Services.Sum(s => s.Documents.Count), await db.ServiceDocuments.CountAsync());
    }

    [Fact]
    public async Task A_bad_file_changes_nothing()
    {
        var file = await ShopPcExport();
        var broken = file with
        {
            Services = file.Services.Select((s, i) => i == 0
                ? s with { Documents = [.. s.Documents, new DocumentRequirement("no_name", "")] }   // a document with no name
                : s).ToList(),
        };

        using var server = new TestHost();
        await using var db = await NewServerDb(server);
        var before = await db.ServiceDocuments.CountAsync();
        var result = await new ServiceSetupTransferService(db, new ServiceContentService(db)).ImportAsFirstAdminAsync(broken, CancellationToken.None);

        Assert.Equal(ResultStatus.ValidationFailed, result.Status);
        Assert.Equal(before, await db.ServiceDocuments.CountAsync());
        Assert.False(await db.ServiceSettings.AnyAsync(s => s.IsActive));
    }

    [Fact]
    public async Task Unknown_format_or_no_admin_is_refused()
    {
        var file = await ShopPcExport();
        using var server = new TestHost();
        await using var db = await NewServerDb(server, withAdmin: false);
        var transfer = new ServiceSetupTransferService(db, new ServiceContentService(db));

        Assert.Equal(ResultStatus.ValidationFailed, (await transfer.ImportAsFirstAdminAsync(file, CancellationToken.None)).Status);
        Assert.Equal(ResultStatus.ValidationFailed,
            (await transfer.ImportAsync(file with { Format = "something-else" }, server.UserId, CancellationToken.None)).Status);
        Assert.False(await db.ServiceSettings.AnyAsync(s => s.IsActive));
    }
}
