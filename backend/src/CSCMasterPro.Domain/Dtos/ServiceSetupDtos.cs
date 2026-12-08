namespace CSCMasterPro.Domain.Dtos;

/// The shop's service setup, carried from one database to another (e.g. a shop PC to the
/// server, docs/deploy-vps.md): which services are on, which were checked, and each
/// service's questions and documents. Reference data only: no customers, applications,
/// logins, portal passwords or bank details.
public record ServiceSetupFile(
    string Format,
    int Version,
    DateTimeOffset ExportedAt,
    IReadOnlyList<ServiceSetupEntry> Services)
{
    public const string FormatName = "cscmasterpro.service-setup";
    public const int CurrentVersion = 1;
}

public record ServiceSetupEntry(
    string Key,
    string Code,
    bool IsActive,
    bool Verified,
    IReadOnlyList<ServiceQuestion> Questions,
    IReadOnlyList<DocumentRequirement> Documents);

public record ServiceSetupImportResult(int Services, int Active, IReadOnlyList<string> Codes);
