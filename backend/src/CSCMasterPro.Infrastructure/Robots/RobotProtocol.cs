using System.Text.Json;
using System.Text.Json.Serialization;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Robots;

/// Server -> agent: one robot step. Name is one of <see cref="RobotCommands"/>; ArgsJson holds its
/// arguments (JSON, <see cref="RobotJson.Options"/>). Over the agent's own outgoing SignalR connection
/// (TLS on the VPS); nothing is stored from it.
public record RobotCommand(string Name, string ArgsJson);

/// Agent -> server. Error: the agent could not run the step at all (no Edge, unknown command, a crash);
/// otherwise ResultJson is the step's result (an OperationResult for most steps).
public record RobotReply(string? ResultJson, string? Error = null);

/// How the server reaches the agent that runs the robot. Implemented over the SignalR hub
/// (Api) or in-process (tests, and development with no separate agent).
public interface IRobotTransport
{
    /// Throws <see cref="RobotUnavailableException"/> when the robot cannot be reached.
    Task<RobotReply> SendAsync(RobotCommand command, TimeSpan timeout, CancellationToken ct);
}

public static class RobotJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        IncludeFields = true,                         // (Content, FileName) tuples
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
}

public static class RobotCommands
{
    public const string Info = "info";
    public const string GetMode = "mode.get";
    public const string SetMode = "mode.set";
    public const string Login = "login";
    public const string Status = "status";
    public const string Captcha = "captcha";
    public const string SubmitCaptcha = "captcha.submit";
    public const string NewCaptcha = "captcha.new";
    public const string Screen = "screen";
    public const string Show = "show";
    public const string OpenService = "service.open";
    public const string Outline = "record.outline";
    public const string RecordClick = "record.click";
    public const string RecordType = "record.type";
    public const string RecordForm = "record.form";
    public const string SearchCan = "can.search";
    public const string LastCan = "can.last";
    public const string SelectedCan = "can.selected";
    public const string SelectCan = "can.select";
    public const string CanPlace = "can.place";
    public const string BackToCan = "can.back";
    public const string ConfirmSelectOtp = "can.select.otp";
    public const string RegisterCan = "can.register";
    public const string CanFormOpen = "canform.open";
    public const string CanFormChoose = "canform.choose";
    public const string CanFormFill = "canform.fill";
    public const string CanFormOtp = "canform.otp";
    public const string CanFormResend = "canform.resend";
    public const string CanFormSubmit = "canform.submit";
    public const string FormIsOpen = "form.isopen";
    public const string FormOpen = "form.open";
    public const string FormSaved = "form.saved";
    public const string FormChoose = "form.choose";
    public const string FormFill = "form.fill";
    public const string FormSubmit = "form.submit";
    public const string UploadRead = "upload.read";
    public const string UploadDocument = "upload.document";
    public const string UploadPreview = "upload.preview";
    public const string Payment = "payment.proceed";
    public const string PayCash = "payment.cash";
    public const string SelfDeclaration = "selfdeclaration";
}

// Arguments of the steps (one record per shape).
public record RobotArgNone;
public record RobotPortalArg(string PortalKey);
public record RobotHiddenArg(bool Hidden);
public record RobotLoginArg(string PortalKey, PortalCredentials Credentials, bool Fresh);
public record RobotTextArg(string PortalKey, string Text);
public record RobotOpenServiceArg(string PortalKey, string Code, string Name);
public record RobotSelectorArg(string PortalKey, string Selector, string? Text = null);
public record RobotSearchCanArg(string PortalKey, string Aadhaar, bool MaskAadhaar);
public record RobotSelectCanArg(string PortalKey, int Index, string? Aadhaar, string? DobIso);
public record RobotProfileArg(IReadOnlyDictionary<string, string> Profile, IReadOnlyDictionary<string, string>? Saved);
public record RobotChooseArg(PortalFormMap? Map, string Field, string Value);
public record RobotValuesArg(PortalFormMap? Map, IReadOnlyDictionary<string, string> Values);
public record RobotMapArg(PortalFormMap Map);
public record RobotMapProfileArg(PortalFormMap Map, IReadOnlyDictionary<string, string> Profile, IReadOnlyDictionary<string, string>? Saved);
public record RobotSavedArg(PortalFormMap Map, string ServiceCode, string? ApplicantName, int? Pick);
public record RobotUploadArg(string PortalText, string Number, IReadOnlyList<RobotFile> Files, string? Crop);
public record RobotPreviewArg(IReadOnlyList<RobotFile> Files, string? PortalText, string? Crop, bool Raw);
public record RobotUnit(bool Done = true);

/// What the agent reports about itself.
public record RobotInfo(bool HasBrowser, string Browser, bool Hidden);
