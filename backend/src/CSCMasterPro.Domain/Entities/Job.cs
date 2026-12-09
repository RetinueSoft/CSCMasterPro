namespace CSCMasterPro.Domain.Entities;

/// One application (shown as "application" in the app): a service, the answers to its
/// questions, and the documents uploaded into its slots. The applicant (customer) is
/// linked once known.
public class Job
{
    public Guid Id { get; set; }
    public Guid? CustomerId { get; set; }
    public string ServiceTypeKey { get; set; } = "";   // service key, e.g. REV-103
    public string AnswersJson { get; set; } = "{}";    // question key -> answer value
    public Guid CreatedBy { get; set; }
    public JobStatus Status { get; set; }
    public decimal ServiceCharge { get; set; }
    public decimal GovtFee { get; set; }
    public string? GovtFeeReference { get; set; }
    public string? ApplicationNumber { get; set; }
    /// The citizen's CAN on the portal, picked by the operator in the CAN step.
    public string? CanNumber { get; set; }
    /// The CAN registration details the operator checked in the app (field name -> value;
    /// never the Aadhaar number), so the form opens with them again.
    public string? CanFormJson { get; set; }
    /// The service application form details the operator checked (e.g. REV-101's communities
    /// and castes; field name -> portal value), so the form opens with them again.
    public string? ServiceFormJson { get; set; }
    /// The operator pressed Complete on the documents step (all start documents checked).
    public DateTimeOffset? DocumentsCompletedAt { get; set; }
    /// e-Sevai said "Service Already applied with same CAN Number" for the CAN in use: the
    /// saved application is opened instead of filling a new form.
    public bool AlreadyApplied { get; set; }
    /// How far the application has got on e-Sevai (set by each step, or by the operator when a step
    /// was done by hand).
    public PortalStage PortalStage { get; set; }
    /// The applicant's mobile number (10 digits): given at step 1, typed on CAN registration, or
    /// read from e-Sevai (the CAN list or the service form); e-Sevai's number wins.
    public string? Mobile { get; set; }
    /// The shop PC (Shop Agent) the application was started on, so the list can say which PC made it.
    /// The name of this application's folder on the shop PC, given by the operator (Print: "Raja Kumar"); null: the automatic name.
    public string? FolderLabel { get; set; }
    public Guid? AgentId { get; set; }
    /// That PC's name when it was started (shown if its key was deleted later).
    public string? AgentName { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<JobStatusChange> History { get; set; } = [];
    public List<JobDocument> Documents { get; set; } = [];
}

/// A file uploaded into one slot of an application. The file itself is the encrypted
/// CustomerDocument; this row says which slot it fills and what was read from it.
public class JobDocument
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public string DocumentKey { get; set; } = "";      // ServiceDocuments.Key
    public DocumentSide Side { get; set; }
    public Guid CustomerDocumentId { get; set; }
    public string FieldsJson { get; set; } = "[]";     // ExtractedField list (never the full Aadhaar no.)
    public string WarningsJson { get; set; } = "[]";
    /// Text read from the image (OCR), Aadhaar numbers masked; null for files not read.
    public string? OcrText { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public Guid UploadedBy { get; set; }
}

public enum DocumentSide { Single, Front, Back }

public class JobStatusChange
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public JobStatus From { get; set; }
    public JobStatus To { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
}

/// The application's progress on e-Sevai, as shown in the Applications list.
public enum PortalStage
{
    None, CanRegistered, ServiceApplied, DocumentsUploaded, PaymentMade,
    Complete,   // paid and the acknowledgement printed
}

public enum JobStatus
{
    Draft, DocumentsReady, Filling, WaitingForOperator, Submitted, Delivered, Billed, Cancelled,
}

/// What a service needs and how it is billed. Seeded per portal (docs/portals-tn.md).
public class ServiceType
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Portal { get; set; } = "";
    public decimal DefaultServiceCharge { get; set; }
    public decimal DefaultGovtFee { get; set; }
    public List<DocumentType> RequiredDocuments { get; set; } = [];
    public string? RexlServiceItemCode { get; set; }
    public string? RexlGovtFeeItemCode { get; set; }
}

/// How to fill one portal page from canonical customer keys. Stored as data so a
/// portal change is fixed by editing the map. JSON shape: docs/architecture.md section 6.
public class FieldMap
{
    public Guid Id { get; set; }
    public string ServiceTypeKey { get; set; } = "";
    public string PageKey { get; set; } = "";
    public string MatchJson { get; set; } = "{}";
    public string FieldsJson { get; set; } = "[]";
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// Everything sent to ReXL goes through here (docs/rexl-bridge.md).
public class RexlOutbox
{
    public Guid Id { get; set; }
    public RexlMessageType Type { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string PayloadJson { get; set; } = "";
    public RexlOutboxStatus Status { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public string? RexlId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
}

public enum RexlMessageType { PartyUpsert, SalesInvoice, GovtFeeExpense }

public enum RexlOutboxStatus { Pending, Sent, Failed }
