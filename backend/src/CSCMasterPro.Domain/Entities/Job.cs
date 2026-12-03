namespace CSCMasterPro.Domain.Entities;

/// One application for one customer (certificate, PAN, admission, exam).
public class Job
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string ServiceTypeKey { get; set; } = "";   // e.g. tn.esevai.community_certificate
    public JobStatus Status { get; set; }
    public decimal ServiceCharge { get; set; }
    public decimal GovtFee { get; set; }
    public string? GovtFeeReference { get; set; }
    public string? ApplicationNumber { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<JobStatusChange> History { get; set; } = [];
}

public class JobStatusChange
{
    public Guid Id { get; set; }
    public Guid JobId { get; set; }
    public JobStatus From { get; set; }
    public JobStatus To { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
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
