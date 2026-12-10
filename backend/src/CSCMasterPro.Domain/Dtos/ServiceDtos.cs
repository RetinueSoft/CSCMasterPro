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
    bool FrontAndBack = false,   // both sides needed: two upload slots
    string Stage = DocumentStages.Start,
    bool? Ocr = null)   // read (QR / OCR) when uploaded; null = DocumentReading's default for the key
{
    public string WhoseLabel => DocumentOwners.Label(Whose);
    /// Is the upload read (OCR) or only kept as a picture? Set in the service's document settings.
    public bool Reads => Ocr ?? DocumentReading.ByDefault(Key);
    public string StageLabel => DocumentStages.Label(Stage);
}

/// Which documents are read (Aadhaar QR / OCR) when uploaded. The service's document settings
/// decide ("Read (OCR)"); until set there, only the ID cards the app knows how to read are.
public static class DocumentReading
{
    public static bool ByDefault(string documentKey)
    {
        var k = documentKey.ToLowerInvariant();
        return k.Contains("aadhaar") || k.Contains("ration") || k.Contains("voter") || k.Contains("epic")
               || k == "pan" || k.StartsWith("pan_") || k.EndsWith("_pan") || k.Contains("pan_card");
    }
}

/// When a document is uploaded in the application.
public static class DocumentStages
{
    /// With the application, before the portal is filled.
    public const string Start = "start";
    /// After the form is filled, just before payment (e.g. the signed self declaration).
    public const string BeforePayment = "before_payment";

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [Start] = "At the start",
        [BeforePayment] = "Before payment",
    };

    public static string Label(string key) => Labels.TryGetValue(key, out var l) ? l : key;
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

// ---------- Applications and document upload ----------

public record CreateApplicationRequest(string ServiceKey, IReadOnlyDictionary<string, string> Answers);

/// What was uploaded into a slot and what was read from it.
public record UploadedDocument(
    Guid Id, string FileName, string ContentType, CSCMasterPro.Domain.Entities.DocumentType DetectedType,
    string? AadhaarMasked, IReadOnlyList<ExtractedField> Fields, IReadOnlyList<string> Warnings, DateTimeOffset UploadedAt,
    string? OcrText = null, bool FullAadhaarKnown = false, bool OnShopPc = false);
// OnShopPc: the image is kept by the Shop Agent on the shop PC; it opens in the agent's window.

/// The operator's corrections to what was read from one upload. A field with an empty
/// value is removed.
/// AadhaarNumber: for Aadhaar uploads, the full number typed or corrected by the operator
/// (saved encrypted; null or empty leaves it as it is).
public record CorrectFieldsRequest(IReadOnlyList<FieldCorrection> Fields, string? AadhaarNumber = null);
public record FieldCorrection(string Key, string Value);

/// One upload slot: a required/optional document, or one side of a two-sided one.
public record UploadSlot(
    string DocumentKey, CSCMasterPro.Domain.Entities.DocumentSide Side, string Name, string? Note,
    string Whose, string WhoseLabel, bool Optional, UploadedDocument? Upload, string Stage = DocumentStages.Start,
    bool Ocr = true);   // read when uploaded (else kept as a picture only)

/// A folder on a shop PC and that PC's name.
public record ShopPcFolder(string Path, string? Pc);

public record ApplicationDto(
    Guid Id, string ServiceKey, string ServiceCode, string ServiceName, CSCMasterPro.Domain.Entities.JobStatus Status,
    IReadOnlyDictionary<string, string> Answers, IReadOnlyList<UploadSlot> Slots,
    int RequiredSlots, int RequiredUploaded, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    string? AadhaarMasked = null, bool FullAadhaarKnown = false, string? CanNumber = null, string? FolderPath = null,
    bool HasPortalForm = false, bool DocumentsCompleted = false, bool AlreadyApplied = false,
    CSCMasterPro.Domain.Entities.PortalStage PortalStage = CSCMasterPro.Domain.Entities.PortalStage.None, string? Mobile = null,
    string? FolderName = null,
    IReadOnlyList<ShopPcFolder>? ShopPcFolders = null);
// ShopPcFolders: where the shop PCs keep the full pictures of the uploads (what the app shows).
// FolderName: the application's folder name ("2026-12-05_PRT_3f2a9c1d"), the same on the server and in the Shop Agent's folder.
// HasPortalForm: the robot can fill this service's application form (a recorded form map exists).
// FolderPath: where the server keeps plain copies of this application's uploads.
// AadhaarMasked / FullAadhaarKnown: from the uploaded Aadhaar (the full number never leaves the server).
// RequiredSlots / RequiredUploaded count only "at the start" documents; "before payment"
// documents are asked for at the payment step.

public record ApplicationListItem(
    Guid Id, string ServiceCode, string ServiceName, CSCMasterPro.Domain.Entities.JobStatus Status,
    int RequiredSlots, int RequiredUploaded, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    CSCMasterPro.Domain.Entities.PortalStage PortalStage = CSCMasterPro.Domain.Entities.PortalStage.None, string? ApplicantName = null,
    string? Mobile = null, string? PcName = null);
// PcName: the shop PC (agent key name) the application was started on.

/// The applicant's mobile number, given by the operator.
public record MobileRequest(string? Mobile);

/// The folder name the operator gave this application (Print), or empty for the automatic name.
public record FolderNameRequest(string? Name, string? Mode = null, List<string>? Exclude = null);
// Mode: null = set it (refused when another application has the name); "check" = only say whether it is free;
// "replace" = take the name from the application that has it (that one goes back to its automatic name);
// "number" = the name, or the first "name 2", "name 3" ... that is free (names in Exclude count as taken: folders
// that already exist on the shop PC).

/// The operator sets the e-Sevai stage by hand (a step done outside the app); Note says why.
public record SetStageRequest(CSCMasterPro.Domain.Entities.PortalStage Stage, string? Note);

/// A portal form shown in the app (e.g. CAN registration): its fields, the portal's own
/// dropdown choices, the values guessed from the application, and where the steps stand.
public record PortalFormDto(IReadOnlyList<PortalFormFieldDto> Fields, string Stage, string Message, string? CanNumber = null,
    IReadOnlyList<string>? SavedHeaders = null, IReadOnlyList<SavedRowDto>? SavedRows = null);
// Stage "pick-saved": e-Sevai's saved applications (SavedHeaders / SavedRows) for the operator to pick one.

/// One row of e-Sevai's Saved Application list: its place in the list and its cells.
public record SavedRowDto(int Index, IReadOnlyList<string> Cells);
// Stage: edit (check the details) > otp (OTP sent; type it) > register (OTP confirmed;
// press Register on e-Sevai) > done (CAN created) / error.

public record PortalFormFieldDto(
    string Name, string Label, string Kind, string? Value, IReadOnlyList<FormOptionDto>? Options, bool Required, bool ReadOnly = false,
    string? ShownWhen = null);

public record FormOptionDto(string Value, string Text);

public record PortalFormChoiceRequest(string Field, string Value);

public record PortalFormFillRequest(IReadOnlyDictionary<string, string> Values);

public record OtpRequest(string Otp);

/// One e-Sevai document type on the upload page, with the application's upload chosen for it.
/// Uploaded: e-Sevai already lists it. Files: the application's uploads for it (front/back joined).
public record PortalDocumentRow(
    string PortalText, string? Slot, IReadOnlyList<Guid> UploadIds, string? FileNames, string? DocumentNumber,
    bool Uploaded, string? Problem = null);

public record PortalDocumentsDto(IReadOnlyList<PortalDocumentRow> Rows, IReadOnlyList<string> PortalChoices, string Message);

public record PortalUploadRequest(IReadOnlyList<PortalUploadItem> Items, bool GoToPayment = false);

public record PortalUploadItem(string PortalText, IReadOnlyList<Guid> UploadIds, string DocumentNumber, string? Crop = null);
