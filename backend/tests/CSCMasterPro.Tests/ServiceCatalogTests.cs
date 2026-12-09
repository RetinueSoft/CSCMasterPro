using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Tests;

public class ServiceCatalogTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    /// A database with the drafts copied in and every service switched on.
    private async Task<(CscDbContext Db, ServiceAvailabilityService Services, ServiceContentService Content)> Seeded()
    {
        var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var services = new ServiceAvailabilityService(db, content);
        foreach (var s in ServiceCatalog.All) await services.SetActiveAsync(s.Key, true, _host.UserId, default);
        return (db, services, content);
    }

    [Fact]
    public void Starting_drafts_follow_the_rules() => Assert.Empty(ServiceCatalog.Problems());

    [Fact]
    public async Task Services_are_the_shops_23_in_priority_order()
    {
        var (db, services, _) = await Seeded();
        await using var _db = db;
        string[] expected =
        [
            "REV-101", "REV-102", "REV-103", "REV-104", "REV-105", "REV-108", "REV-109", "REV-115", "REV-114",
            "REV-116", "REV-120", "REV-201", "TNE-501", "COC-101", "COC-102", "REV-202", "REV-203", "REV-204",
            "REV-111", "REV-113", "REV-117", "REV-118", "REV-119", "PRT",
        ];
        Assert.Equal(expected, (await services.ListActiveAsync(default)).Select(s => s.Code).ToArray());
    }

    [Fact]
    public async Task Drafts_are_copied_into_the_tables_once()
    {
        var (db, _, content) = await Seeded();
        await using var _db = db;
        var draft = ServiceCatalog.Find("REV-103")!;
        var (questions, documents) = await content.LoadAsync("REV-103", default);
        Assert.Equal(draft.Questions.Select(q => q.Key), questions.Select(q => q.Key));
        Assert.Equal(draft.Documents.Select(d => (d.Key, d.Whose)), documents.Select(d => (d.Key, d.Whose)));

        // Admin removes everything: a second start must not copy the drafts back.
        Assert.Equal(ResultStatus.Success,
            (await content.SaveAsync("REV-120", new ServiceContentSaveRequest(false, [], []), _host.UserId, default)).Status);
        Assert.Equal(0, await content.SeedAsync(default));
        Assert.Empty((await content.LoadAsync("REV-120", default)).Documents);
    }

    [Fact]
    public async Task Answers_decide_the_documents()
    {
        var (db, services, _) = await Seeded();
        await using var _db = db;
        var withParent = (await services.RequirementsAsync("REV-101", new Dictionary<string, string> { ["parent_has_certificate"] = "yes" }, default)).Value!;
        var withoutParent = (await services.RequirementsAsync("REV-101", new Dictionary<string, string> { ["parent_has_certificate"] = "no" }, default)).Value!;

        Assert.Contains(withParent.Documents, d => d.Key == "parent_community_certificate");
        Assert.DoesNotContain(withParent.Documents, d => d.Key == "school_record");
        Assert.Contains(withoutParent.Documents, d => d.Key == "school_record");
        Assert.Empty(withParent.UnansweredQuestions);
    }

    [Fact]
    public async Task Income_certificate_is_in_the_earning_members_name()
    {
        var (db, services, _) = await Seeded();
        await using var _db = db;
        var none = (await services.RequirementsAsync("REV-103", new Dictionary<string, string>(), default)).Value!;
        Assert.Equal(["occupation"], none.UnansweredQuestions);
        Assert.DoesNotContain(none.Documents, d => d.Key == "salary_certificate");

        var r = (await services.RequirementsAsync("REV-103", new Dictionary<string, string> { ["occupation"] = "salaried" }, default)).Value!;
        Assert.All(r.Documents.Where(d => d.Key != "ration_card"), d => Assert.Equal("applicant", d.Whose));
        Assert.Equal("family", r.Documents.Single(d => d.Key == "ration_card").Whose);
    }

    [Fact]
    public async Task Bad_answers_and_unknown_service_are_rejected()
    {
        var (db, services, _) = await Seeded();
        await using var _db = db;
        Assert.Equal(ResultStatus.ValidationFailed,
            (await services.RequirementsAsync("REV-103", new Dictionary<string, string> { ["occupation"] = "pilot" }, default)).Status);
        Assert.Equal(ResultStatus.NotFound, (await services.RequirementsAsync("nope", new Dictionary<string, string>(), default)).Status);
    }

    [Fact]
    public async Task Editor_saves_new_questions_and_documents_with_generated_keys()
    {
        var (db, services, content) = await Seeded();
        await using var _db = db;
        var request = new ServiceContentSaveRequest(true,
            [new ServiceQuestion("", "Is the applicant married?", [new AnswerOption("", "Yes"), new AnswerOption("", "No")])],
            [
                new DocumentRequirement("", "Aadhaar card"),
                new DocumentRequirement("", "Marriage certificate", WhenQuestion: "is_the_applicant_married", WhenAnswers: ["yes"], Whose: DocumentOwners.Couple),
            ]);

        var saved = await content.SaveAsync("REV-120", request, _host.UserId, default);

        Assert.Equal(ResultStatus.Success, saved.Status);
        Assert.Equal("is_the_applicant_married", saved.Value!.Questions[0].Key);
        Assert.Equal(["yes", "no"], saved.Value.Questions[0].Options.Select(o => o.Value).ToArray());
        Assert.Equal(["aadhaar_card", "couple_marriage_certificate"], saved.Value.Documents.Select(d => d.Key).ToArray());

        var married = (await services.RequirementsAsync("REV-120", new Dictionary<string, string> { ["is_the_applicant_married"] = "yes" }, default)).Value!;
        Assert.Equal(2, married.Documents.Count);
        Assert.True((await services.GetActiveAsync("REV-120", default)).Value!.Verified);
    }

    [Fact]
    public async Task Editor_rejects_a_question_that_decides_no_required_document()
    {
        var (db, _, content) = await Seeded();
        await using var _db = db;
        var before = await content.LoadAsync("REV-102", default);
        var request = new ServiceContentSaveRequest(false,
            [new ServiceQuestion("q", "Unneeded question?", [new AnswerOption("yes", "Yes"), new AnswerOption("no", "No")])],
            [
                new DocumentRequirement("a", "Aadhaar card"),
                new DocumentRequirement("b", "Something", Optional: true, WhenQuestion: "q", WhenAnswers: ["yes"]),
                new DocumentRequirement("c", "Bad owner", Whose: "neighbour"),
                new DocumentRequirement("d", "Bad answer", WhenQuestion: "q", WhenAnswers: ["maybe"]),
            ]);

        var result = await content.SaveAsync("REV-102", request, _host.UserId, default);

        Assert.Equal(ResultStatus.ValidationFailed, result.Status);
        Assert.Contains("does not change any required document", result.FieldErrors!["questions.0"]);
        Assert.Contains("whose", result.FieldErrors["documents.2"]);
        Assert.Contains("answer", result.FieldErrors["documents.3"]);
        // Nothing changed.
        Assert.Equal(before.Documents.Select(d => d.Key), (await content.LoadAsync("REV-102", default)).Documents.Select(d => d.Key));
    }
}

public class ServiceAvailabilityTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task All_services_start_inactive_and_only_active_ones_are_offered()
    {
        await using var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);
        var s = new ServiceAvailabilityService(db, content);

        Assert.Empty(await s.ListActiveAsync(default));
        Assert.All(await s.ListAllAsync(default), a => Assert.False(a.IsActive));
        Assert.Equal(ResultStatus.NotFound, (await s.GetActiveAsync("REV-103", default)).Status);
        Assert.Equal(ResultStatus.NotFound, (await s.RequirementsAsync("REV-103", new Dictionary<string, string>(), default)).Status);

        await s.SetActiveAsync("REV-103", true, _host.UserId, default);
        await s.SetActiveAsync("REV-101", true, _host.UserId, default);

        // Shop priority order is kept: REV-101 before REV-103.
        Assert.Equal(["REV-101", "REV-103"], (await s.ListActiveAsync(default)).Select(x => x.Code).ToArray());
        Assert.Equal(ResultStatus.Success, (await s.GetActiveAsync("REV-103", default)).Status);

        await s.SetActiveAsync("REV-103", false, _host.UserId, default);
        Assert.Equal(["REV-101"], (await s.ListActiveAsync(default)).Select(x => x.Code).ToArray());
        Assert.Equal(3, await db.AuditEntries.CountAsync(a => a.Action.StartsWith("settings.service.")));

        Assert.Equal(ResultStatus.NotFound, (await s.SetActiveAsync("NOPE", true, _host.UserId, default)).Status);
    }
}

public class FrontAndBackTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Front_and_back_is_seeded_for_two_sided_cards_and_saved_by_the_editor()
    {
        await using var db = _host.NewDb();
        var content = new ServiceContentService(db);
        await content.SeedAsync(default);

        var (_, docs) = await content.LoadAsync("REV-103", default);
        Assert.True(docs.Single(d => d.Key == "aadhaar").FrontAndBack);
        Assert.True(docs.Single(d => d.Key == "ration_card").FrontAndBack);
        Assert.False(docs.Single(d => d.Key == "photo").FrontAndBack);

        var edited = docs.Select(d => d.Key == "photo" ? d with { FrontAndBack = true } : d with { FrontAndBack = false }).ToList();
        var (questions, _) = await content.LoadAsync("REV-103", default);
        Assert.Equal(ResultStatus.Success,
            (await content.SaveAsync("REV-103", new ServiceContentSaveRequest(false, questions, edited), _host.UserId, default)).Status);

        var (_, after) = await content.LoadAsync("REV-103", default);
        Assert.Equal(["photo"], after.Where(d => d.FrontAndBack).Select(d => d.Key).ToArray());
    }
}
