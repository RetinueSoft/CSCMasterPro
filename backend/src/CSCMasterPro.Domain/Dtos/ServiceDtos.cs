namespace CSCMasterPro.Domain.Dtos;

/// A service the shop offers (certificate, PAN, admission, exam). Questions asked
/// first decide which documents are needed (docs/architecture.md section 5).
public record ServiceDefinition(
    string Key,
    string Code,              // e-Sevai service code, e.g. REV-101
    string Name,
    string Category,
    string PortalKey,
    string Description,
    decimal? DepartmentCharge,
    decimal? ServiceCharge,
    string? ChargeNote,
    IReadOnlyList<ServiceQuestion> Questions,
    IReadOnlyList<DocumentRequirement> Documents,
    bool Verified);   // false = draft questions/documents, to be checked by the shop

public record ServiceQuestion(string Key, string Text, IReadOnlyList<AnswerOption> Options);

public record AnswerOption(string Value, string Label);

/// A document the service needs. <see cref="Whose"/> says whose document it is (see
/// <see cref="DocumentOwners"/>): e.g. for a child's income certificate the salary
/// certificate is the earning parent's, not the child's. With
/// <see cref="WhenQuestion"/> set it is needed only when that question's answer is one
/// of <see cref="WhenAnswers"/>.
public record DocumentRequirement(
    string Key,
    string Name,
    string? Note = null,
    bool Optional = false,
    string? WhenQuestion = null,
    IReadOnlyList<string>? WhenAnswers = null,
    string Whose = DocumentOwners.Applicant,
    bool FrontAndBack = false)   // both sides needed: two upload slots
{
    public string WhoseLabel => DocumentOwners.Label(Whose);
}

/// Whose document it is. Keys are stable; labels are what the operator sees.
public static class DocumentOwners
{
    public const string Applicant = "applicant";
    public const string Family = "family";
    public const string EarningMember = "earning_member";
    public const string Parents = "parents";
    public const string ParentOrSibling = "parent_or_sibling";
    public const string Siblings = "siblings";
    public const string Husband = "husband";
    public const string Wife = "wife";
    public const string Couple = "couple";
    public const string Deceased = "deceased";
    public const string EachHeir = "each_heir";
    public const string Guardian = "guardian";
    public const string HouseOwner = "house_owner";
    public const string Children = "children";
    public const string PersonBorn = "person_born";

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [Applicant] = "Applicant",
        [Family] = "Family",
        [EarningMember] = "Earning member (whose income)",
        [Parents] = "Father and mother",
        [ParentOrSibling] = "Father / mother / brother / sister",
        [Siblings] = "Brothers and sisters",
        [Husband] = "Husband",
        [Wife] = "Wife",
        [Couple] = "Husband and wife",
        [Deceased] = "Deceased person",
        [EachHeir] = "Each legal heir",
        [Guardian] = "Guardian of minor heirs",
        [HouseOwner] = "House owner",
        [Children] = "Children",
        [PersonBorn] = "Person whose birth is registered",
    };

    public static string Label(string key) => Labels.TryGetValue(key, out var l) ? l : key;
}

/// Card on the home page.
public record ServiceSummary(
    string Key, string Code, string Name, string Category, string PortalKey, string Description,
    decimal? DepartmentCharge, decimal? ServiceCharge, string? ChargeNote,
    int QuestionCount, int AlwaysNeededDocuments, bool Verified);

/// The documents needed for one set of answers.
public record RequirementsRequest(IReadOnlyDictionary<string, string> Answers);

public record RequirementsResult(
    IReadOnlyList<DocumentRequirement> Documents,
    IReadOnlyList<string> UnansweredQuestions);

/// Row on the Config page's Services tab.
public record ServiceActivation(string Key, string Code, string Name, string Category, bool IsActive, bool IsVerified,
    int QuestionCount, int DocumentCount);

public record SetServiceActiveRequest(bool IsActive);

/// Editor: one service's questions and documents. Keys and option values may be left
/// empty for new items; the server makes them from the text.
public record ServiceContent(
    string Key, string Code, string Name, bool Verified,
    IReadOnlyList<ServiceQuestion> Questions, IReadOnlyList<DocumentRequirement> Documents);

public record ServiceContentSaveRequest(
    bool Verified, IReadOnlyList<ServiceQuestion> Questions, IReadOnlyList<DocumentRequirement> Documents);

public record DocumentOwnerInfo(string Key, string Label);
