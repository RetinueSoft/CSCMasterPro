using CSCMasterPro.Domain.Entities;

namespace CSCMasterPro.Domain.Dtos;

public record LoginRequest(string Phone, string Password);
public record UserDto(Guid Id, string Name, string Phone, UserRole Role);
public record LoginResponse(string AccessToken, UserDto User);

/// One value read from a document, for the review screen.
public record ExtractedField(string Key, string Value, FieldSource Source, float Confidence);

/// Result of scanning one image. <see cref="ScanId"/> is the stored (encrypted)
/// document; pass it back in <see cref="CustomerSaveRequest.ScanIds"/> to attach it.
public record ScanResult(
    Guid? ScanId,
    DocumentType DocumentType,
    bool QrFound,
    bool? QrSignatureValid,
    string? AadhaarMasked,
    bool FullAadhaarRead,           // full number found (kept encrypted with the scan, never sent)
    IReadOnlyList<ExtractedField> Fields,
    IReadOnlyList<string> Warnings,
    string? OcrText);

public record FieldValue(string Key, string Value, FieldSource Source, Guid? SourceDocumentId, float? Confidence);

/// Save a reviewed profile. Fields not listed are left as they are; a field sent with
/// an empty value is removed.
public record CustomerSaveRequest(IReadOnlyList<FieldValue> Fields, IReadOnlyList<Guid> ScanIds);

public record CustomerListItem(Guid Id, string DisplayName, string? Mobile, string? DateOfBirth, string? AadhaarMasked, DateTimeOffset UpdatedAt);

public record CustomerFieldDto(string Key, string Value, FieldSource Source, Guid? SourceDocumentId, float? Confidence, DateTimeOffset UpdatedAt);

public record CustomerDocumentDto(Guid Id, DocumentType Type, string OriginalFileName, string ContentType, string? DocumentNumberMasked, DateTimeOffset UploadedAt, DateTimeOffset? DeleteAfter);

public record CustomerDto(
    Guid Id, string DisplayName, string? Mobile, string? DateOfBirth, string? AadhaarMasked, bool HasFullAadhaar,
    IReadOnlyList<CustomerFieldDto> Fields, IReadOnlyList<CustomerDocumentDto> Documents,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public record RevealAadhaarRequest(string Reason);
public record RevealAadhaarResponse(string AadhaarNumber);
