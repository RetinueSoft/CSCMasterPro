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
/// HasEdge: the browser the e-Sevai robot drives (Microsoft Edge) is installed on this PC.
/// Robot: this agent runs the e-Sevai robot (agents before 0.2 do not).
public record AgentInfo(string MachineName, string Folder, bool FolderWritable, string Version, bool HasEdge = false, bool Robot = false);

/// Id / Label: which agent this is (the one on the operator's own PC). Legacy: it connected with the old shared key.
public record AgentStatus(bool Online, string? MachineName, string? Folder, bool FolderWritable, string? Version, DateTimeOffset? Since,
    bool HasEdge = false, bool Robot = false, Guid? Id = null, string? Label = null, bool Legacy = false);

/// Server -> agent, in answer to Hello: the id and name the server knows this agent by (the agent keeps the id and
/// shows it to the web app on this PC, GET http://127.0.0.1:47821/whoami).
public record AgentIdentity(Guid Id, string Label);

/// One shop PC's agent as Config > Storage lists it. Online = connected now. Legacy = uses the old shared key
/// (not listed until it connects; it has no key of its own to revoke).
public record AgentSummary(Guid Id, string Name, string? Machine, bool Online, string? Folder, string? Version, bool HasEdge,
    bool Legacy, bool Revoked, DateTimeOffset? LastSeenAt);

public record CreateAgentRequest(string Name);
public record RenameAgentRequest(string Name);
/// Key: shown once (typed into the agent, or as the installer key: https://server#key).
public record AgentCreated(Guid Id, string Name, string Key);

public record AgentKeyResponse(string Key);

public record SetAgentFolderRequest(string Folder);

/// The Shop Agent installer the server offers on Config > Storage (deploy/build-agent-installer.ps1).
public record AgentInstallerInfo(bool Available, string FileName, string? Version, long SizeBytes);
