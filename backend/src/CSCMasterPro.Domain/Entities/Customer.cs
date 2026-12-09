namespace CSCMasterPro.Domain.Entities;

/// One person. Details live in <see cref="CustomerField"/> rows keyed by canonical
/// keys (see <see cref="Common.CanonicalKeys"/>), so portals are filled from keys and a
/// new portal never needs a schema change. See docs/architecture.md section 4.
public class Customer
{
    public Guid Id { get; set; }
    public string DisplayName { get; set; } = "";
    public string? Mobile { get; set; }
    public string? DateOfBirth { get; set; }            // yyyy-MM-dd, copied from the dob field for search/dedupe

    /// Masked only (XXXX XXXX 1234). The full number, when known, is in
    /// <see cref="AadhaarEncrypted"/>; reading it is logged.
    public string? AadhaarMasked { get; set; }
    public byte[]? AadhaarEncrypted { get; set; }
    /// Keyed one-way code of the full number, to search by Aadhaar without decrypting.
    public string? AadhaarHash { get; set; }

    public string? RexlPartyId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public List<CustomerField> Fields { get; set; } = [];
    public List<CustomerRelation> Relations { get; set; } = [];
    public List<CustomerDocument> Documents { get; set; } = [];
}

public class CustomerField
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public FieldSource Source { get; set; }
    public Guid? SourceDocumentId { get; set; }
    public float? Confidence { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class CustomerRelation
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    public Guid RelatedCustomerId { get; set; }
    public RelationType Type { get; set; }
}

/// An uploaded image/PDF, stored encrypted on the shop PC. A scan starts with no
/// customer (CustomerId null) and a short <see cref="DeleteAfter"/>; saving the
/// customer attaches it and sets the normal retention.
public class CustomerDocument
{
    public Guid Id { get; set; }
    public Guid? CustomerId { get; set; }
    public DocumentType Type { get; set; }
    public string OriginalFileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public string StoredFileName { get; set; } = "";           // empty when the file is only on the shop PC
    /// Where the Shop Agent keeps the file on the shop PC (the image never came to the server).
    public string? LocalPath { get; set; }
    /// The Shop Agent (PC) that keeps LocalPath; its viewer / delete go to that agent only. Null: before agents had ids.
    public Guid? AgentId { get; set; }
    public string? DocumentNumberMasked { get; set; }
    public byte[]? DocumentNumberEncrypted { get; set; }  // full Aadhaar no. read from this document, if any
    public string? AadhaarHash { get; set; }              // keyed one-way code, for search
    public DateTimeOffset UploadedAt { get; set; }
    public Guid UploadedBy { get; set; }
    public DateTimeOffset? DeleteAfter { get; set; }
}

public enum FieldSource { AadhaarQr, Ocr, Operator, Portal }

public enum RelationType { Father, Mother, Spouse, Guardian, Child }

public enum DocumentType
{
    Unknown, AadhaarCard, PanCard, VoterId, RationCard, DrivingLicence, Passport,
    BirthCertificate, TransferCertificate, MarkSheet, CommunityCertificate,
    IncomeCertificate, Photo, Signature, Other,
}
