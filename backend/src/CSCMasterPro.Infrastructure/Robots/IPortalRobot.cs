using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Robots;

/// A file for e-Sevai's upload page. Path: the picture the Shop Agent keeps on the shop PC (only
/// the path travels; the agent reads it there). Content: a file the server keeps itself (an
/// encrypted copy), sent to the shop PC for the upload.
public record RobotFile(string? Path, byte[]? Content, string FileName);

/// A prepared document picture the operator can check. Content: sent back when every file is one
/// the server keeps itself. Path: the picture made from the agent's own images stays on the shop
/// PC (in its folder) and is shown by the agent's viewer window.
public record RobotPreview(byte[]? Content, string? ContentType, string? Path);

/// The e-Sevai robot as the server sees it. The robot itself (Playwright + Edge) runs inside the
/// Shop Agent on the shop PC; <see cref="AgentPortalRobot"/> sends each call there. The server keeps
/// all decisions and business rules; the robot only drives the portal's pages.
/// A call fails with <see cref="RobotUnavailableException"/> when no agent is connected, the agent
/// is too old, Edge is missing or the agent does not answer; results that return an
/// <see cref="OperationResult"/> turn that into a Conflict with the reason.
public interface IPortalRobot
{
    /// Hidden (default) or a visible Edge window; per shop PC, used from the next login.
    Task<bool> GetHiddenAsync(CancellationToken ct);
    Task<bool> SetHiddenAsync(bool hidden, CancellationToken ct);

    /// Reads the saved login (audited) and starts the login on the shop PC; fresh = "Log in again".
    Task<OperationResult<RobotStatus>> StartLoginAsync(string portalKey, Guid userId, CancellationToken ct, bool fresh = false);
    Task<RobotStatus> StatusAsync(string portalKey, CancellationToken ct);
    Task<byte[]?> CaptchaImageAsync(string portalKey, CancellationToken ct);
    Task<OperationResult<RobotStatus>> SubmitCaptchaAsync(string portalKey, string text, CancellationToken ct);
    Task<OperationResult<RobotStatus>> NewCaptchaAsync(string portalKey, CancellationToken ct);
    Task<byte[]?> ScreenAsync(string portalKey, CancellationToken ct);
    Task<OperationResult<RobotStatus>> ShowBrowserAsync(string portalKey, CancellationToken ct);
    Task<OperationResult<RobotStatus>> OpenServiceAsync(string portalKey, string code, string name, CancellationToken ct);

    // Record helpers (admin)
    Task<PageOutline?> OutlineAsync(string portalKey, CancellationToken ct);
    Task<OperationResult<PageOutline>> RecordClickAsync(string portalKey, string selector, CancellationToken ct);
    Task<OperationResult<PageOutline>> RecordTypeAsync(string portalKey, string selector, string text, CancellationToken ct);
    Task<OperationResult<string>> RecordCurrentFormAsync(string portalKey, CancellationToken ct);

    // CAN step
    Task<OperationResult<CanSearchResult>> SearchCanAsync(string portalKey, string aadhaar, CancellationToken ct, bool maskAadhaar = true);
    Task<CanSearchResult?> LastCanResultAsync(CancellationToken ct);
    Task<string?> SelectedCanAsync(CancellationToken ct);
    Task<OperationResult<RobotStatus>> SelectCanAsync(string portalKey, int index, string? aadhaar, string? dobIso, CancellationToken ct);
    Task<string> CanPlaceAsync(string portalKey, CancellationToken ct);
    Task<bool> BackToCanSearchAsync(string portalKey, CancellationToken ct);
    Task<OperationResult<RobotStatus>> ConfirmSelectOtpAsync(string portalKey, string otp, CancellationToken ct);
    Task<OperationResult<RobotStatus>> RegisterCanAsync(string portalKey, CancellationToken ct);

    // CAN registration form
    Task<OperationResult<PortalFormDto>> OpenCanFormAsync(IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct);
    Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseCanOptionAsync(string field, string value, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> FillCanAndSendOtpAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> ConfirmCanOtpAsync(string otp, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> ResendCanOtpAsync(CancellationToken ct);
    Task<OperationResult<PortalFormDto>> SubmitCanRegistrationAsync(CancellationToken ct);

    // The service's own form
    Task<bool> IsFormOpenAsync(PortalFormMap map, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> OpenServiceFormAsync(PortalFormMap map, IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> OpenSavedApplicationAsync(PortalFormMap map, string serviceCode, string? applicantName, CancellationToken ct, int? pick = null);
    Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseServiceFormOptionAsync(PortalFormMap map, string field, string value, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> FillServiceFormAsync(PortalFormMap map, IReadOnlyDictionary<string, string> values, CancellationToken ct);
    Task<OperationResult<PortalFormDto>> SubmitServiceFormAsync(PortalFormMap map, CancellationToken ct);

    // Documents and payment
    Task<OperationResult<UploadPageState>> ReadUploadPageAsync(CancellationToken ct);
    /// The agent joins / shrinks / crops the pictures on the shop PC, then uploads them.
    Task<OperationResult<string>> UploadDocumentAsync(string portalText, string number, IReadOnlyList<RobotFile> files, string? crop, CancellationToken ct);
    Task<OperationResult<RobotPreview>> PreviewDocumentAsync(IReadOnlyList<RobotFile> files, string? portalText, string? crop, bool raw, CancellationToken ct);
    Task<OperationResult<string>> ProceedToPaymentAsync(CancellationToken ct);
    Task<OperationResult<(string Message, byte[] Receipt)>> PayByCashAsync(CancellationToken ct);
    Task<OperationResult<(byte[] Content, string FileName)>> DownloadSelfDeclarationAsync(CancellationToken ct);
}

/// The robot cannot be reached (no Shop Agent, no Edge, agent too old, no answer). The message
/// says what to do and is shown in the app (HTTP 409).
public sealed class RobotUnavailableException(string message) : Exception(message);
