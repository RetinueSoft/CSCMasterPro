using CSCMasterPro.Domain.Entities;

namespace CSCMasterPro.Domain.Dtos;

// Messages between the server and the Shop Agent (a tray program on the shop PC that
// connects out to the server). Images stay on the shop PC: only paths and the details
// read from them travel.

/// Server -> agent: let the operator pick a file (Windows "Open" dialog), copy it into
/// {agent folder}/{Folder}/{FileBaseName}.ext and read it when Read is true.
public record AgentPickRequest(string Folder, string FileBaseName, DocumentType? ExpectedCard, bool Read, string Title);

/// Agent -> server: what was picked and read. Cancelled: the operator closed the dialog.
/// AadhaarNumber: the full number when read (encrypted on the server, never shown in logs).
/// OcrText has Aadhaar numbers masked.
public record AgentReading(
    bool Cancelled, string? Path, string? FileName, string? ContentType, DocumentType Type,
    IReadOnlyList<ExtractedField> Fields, IReadOnlyList<string> Warnings, string? OcrText,
    string? AadhaarNumber, string? Masked, string? Error = null);

/// Server -> agent: show one image in the agent's viewer window (rotate, zoom, Read again).
public record AgentViewRequest(Guid ApplicationId, Guid JobDocumentId, string Path, string Title, DocumentType? ExpectedCard, bool CanRead);

/// Agent -> server, when it connects and when its folder changes.
public record AgentInfo(string MachineName, string Folder, bool FolderWritable, string Version);

public record AgentStatus(bool Online, string? MachineName, string? Folder, bool FolderWritable, string? Version, DateTimeOffset? Since);

public record AgentKeyResponse(string Key);

public record SetAgentFolderRequest(string Folder);

/// The Shop Agent installer the server offers on Config > Storage (deploy/build-agent-installer.ps1).
public record AgentInstallerInfo(bool Available, string FileName, string? Version, long SizeBytes);
