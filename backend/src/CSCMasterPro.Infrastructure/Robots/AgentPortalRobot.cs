using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CSCMasterPro.Infrastructure.Robots;

/// <see cref="IPortalRobot"/> for the server: every step is a command to the Shop Agent on the shop PC,
/// where <see cref="RobotCommandHost"/> runs it with Playwright against the PC's own Edge.
/// The server decides; the robot (on the PC) only drives the pages. The saved portal password is read
/// here (audited, <see cref="SettingsService.GetPortalCredentialsAsync"/>) and sent with each login over
/// the agent's own connection; the agent keeps it in memory only and never writes it down.
public sealed class AgentPortalRobot(IRobotTransport transport, IServiceScopeFactory scopes) : IPortalRobot
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);   // uploads, payment

    private async Task<T> CallAsync<T>(string name, object? args, TimeSpan timeout, CancellationToken ct)
    {
        var reply = await transport.SendAsync(
            new RobotCommand(name, JsonSerializer.Serialize(args ?? new RobotArgNone(), RobotJson.Options)), timeout, ct);
        if (reply.Error is not null) throw new RobotUnavailableException(reply.Error);
        return reply.ResultJson is null
            ? default!
            : JsonSerializer.Deserialize<T>(reply.ResultJson, RobotJson.Options)!;
    }

    /// Like CallAsync for steps that answer with an OperationResult: "robot unreachable" becomes a Conflict.
    private async Task<OperationResult<T>> ResultAsync<T>(string name, object? args, TimeSpan timeout, CancellationToken ct)
    {
        try { return await CallAsync<OperationResult<T>>(name, args, timeout, ct); }
        catch (RobotUnavailableException ex) { return OperationResult<T>.Conflict(ex.Message); }
    }

    public async Task<bool> GetHiddenAsync(CancellationToken ct) =>
        (await CallAsync<RobotInfo>(RobotCommands.GetMode, null, Quick, ct)).Hidden;

    public async Task<bool> SetHiddenAsync(bool hidden, CancellationToken ct) =>
        (await CallAsync<RobotInfo>(RobotCommands.SetMode, new RobotHiddenArg(hidden), Quick, ct)).Hidden;

    public async Task<OperationResult<RobotStatus>> StartLoginAsync(string portalKey, Guid userId, CancellationToken ct, bool fresh = false)
    {
        if (!PortalCatalog.LoginMaps.ContainsKey(portalKey))
            return OperationResult<RobotStatus>.NotFound("The robot cannot log in to this portal yet.");
        // Is the agent there before the password is read (and the read audited)?
        try
        {
            var info = await CallAsync<RobotInfo>(RobotCommands.Info, null, Quick, ct);
            if (!info.HasBrowser)
                return OperationResult<RobotStatus>.Conflict(
                    $"{info.Browser} is not installed on the shop PC, so the e-Sevai robot cannot open its window. Install {info.Browser} on that PC, then try again.");
        }
        catch (RobotUnavailableException ex) { return OperationResult<RobotStatus>.Conflict(ex.Message); }

        OperationResult<PortalCredentials> creds;
        using (var scope = scopes.CreateScope())
            creds = await scope.ServiceProvider.GetRequiredService<SettingsService>()
                .GetPortalCredentialsAsync(portalKey, userId, "robot login on the Shop Agent", ct);
        if (creds.Status != ResultStatus.Success) return OperationResult<RobotStatus>.NotFound(creds.Error!);
        return await ResultAsync<RobotStatus>(RobotCommands.Login, new RobotLoginArg(portalKey, creds.Value!, fresh), Step, ct);
    }

    public async Task<RobotStatus> StatusAsync(string portalKey, CancellationToken ct)
    {
        try { return await CallAsync<RobotStatus>(RobotCommands.Status, new RobotPortalArg(portalKey), Quick, ct); }
        catch (RobotUnavailableException ex)
        {
            return new RobotStatus(portalKey, RobotState.NotStarted, ex.Message, DateTimeOffset.UtcNow);
        }
    }

    public Task<byte[]?> CaptchaImageAsync(string portalKey, CancellationToken ct) =>
        Quiet<byte[]?>(RobotCommands.Captcha, new RobotPortalArg(portalKey), ct);

    public Task<byte[]?> ScreenAsync(string portalKey, CancellationToken ct) =>
        Quiet<byte[]?>(RobotCommands.Screen, new RobotPortalArg(portalKey), ct);

    public Task<PageOutline?> OutlineAsync(string portalKey, CancellationToken ct) =>
        Quiet<PageOutline?>(RobotCommands.Outline, new RobotPortalArg(portalKey), ct);

    /// A picture / page that is simply "not there" when the robot is unreachable.
    private async Task<T?> Quiet<T>(string name, object args, CancellationToken ct)
    {
        try { return await CallAsync<T?>(name, args, Step, ct); }
        catch (RobotUnavailableException) { return default; }
    }

    public Task<OperationResult<RobotStatus>> SubmitCaptchaAsync(string portalKey, string text, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.SubmitCaptcha, new RobotTextArg(portalKey, text), Step, ct);

    public Task<OperationResult<RobotStatus>> NewCaptchaAsync(string portalKey, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.NewCaptcha, new RobotPortalArg(portalKey), Step, ct);

    public Task<OperationResult<RobotStatus>> ShowBrowserAsync(string portalKey, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.Show, new RobotPortalArg(portalKey), Step, ct);

    public Task<OperationResult<RobotStatus>> OpenServiceAsync(string portalKey, string code, string name, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.OpenService, new RobotOpenServiceArg(portalKey, code, name), Step, ct);

    public Task<OperationResult<PageOutline>> RecordClickAsync(string portalKey, string selector, CancellationToken ct) =>
        ResultAsync<PageOutline>(RobotCommands.RecordClick, new RobotSelectorArg(portalKey, selector), Step, ct);

    public Task<OperationResult<PageOutline>> RecordTypeAsync(string portalKey, string selector, string text, CancellationToken ct) =>
        ResultAsync<PageOutline>(RobotCommands.RecordType, new RobotSelectorArg(portalKey, selector, text), Step, ct);

    public Task<OperationResult<string>> RecordCurrentFormAsync(string portalKey, CancellationToken ct) =>
        ResultAsync<string>(RobotCommands.RecordForm, new RobotPortalArg(portalKey), Step, ct);

    public Task<OperationResult<CanSearchResult>> SearchCanAsync(string portalKey, string aadhaar, CancellationToken ct, bool maskAadhaar = true) =>
        ResultAsync<CanSearchResult>(RobotCommands.SearchCan, new RobotSearchCanArg(portalKey, aadhaar, maskAadhaar), Step, ct);

    public async Task<CanSearchResult?> LastCanResultAsync(CancellationToken ct) =>
        await CallAsync<CanSearchResult?>(RobotCommands.LastCan, null, Quick, ct);

    public async Task<string?> SelectedCanAsync(CancellationToken ct) =>
        await CallAsync<string?>(RobotCommands.SelectedCan, null, Quick, ct);

    public Task<OperationResult<RobotStatus>> SelectCanAsync(string portalKey, int index, string? aadhaar, string? dobIso, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.SelectCan, new RobotSelectCanArg(portalKey, index, aadhaar, dobIso), Step, ct);

    public Task<string> CanPlaceAsync(string portalKey, CancellationToken ct) =>
        CallAsync<string>(RobotCommands.CanPlace, new RobotPortalArg(portalKey), Step, ct);

    public Task<bool> BackToCanSearchAsync(string portalKey, CancellationToken ct) =>
        CallAsync<bool>(RobotCommands.BackToCan, new RobotPortalArg(portalKey), Step, ct);

    public Task<OperationResult<RobotStatus>> ConfirmSelectOtpAsync(string portalKey, string otp, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.ConfirmSelectOtp, new RobotTextArg(portalKey, otp), Step, ct);

    public Task<OperationResult<RobotStatus>> RegisterCanAsync(string portalKey, CancellationToken ct) =>
        ResultAsync<RobotStatus>(RobotCommands.RegisterCan, new RobotPortalArg(portalKey), Step, ct);

    public Task<OperationResult<PortalFormDto>> OpenCanFormAsync(IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.CanFormOpen, new RobotProfileArg(profile, saved), Step, ct);

    public Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseCanOptionAsync(string field, string value, CancellationToken ct) =>
        ResultAsync<IReadOnlyList<PortalFormFieldDto>>(RobotCommands.CanFormChoose, new RobotChooseArg(null, field, value), Step, ct);

    public Task<OperationResult<PortalFormDto>> FillCanAndSendOtpAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.CanFormFill, new RobotValuesArg(null, values), Step, ct);

    public Task<OperationResult<PortalFormDto>> ConfirmCanOtpAsync(string otp, CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.CanFormOtp, new RobotTextArg("", otp), Step, ct);

    public Task<OperationResult<PortalFormDto>> ResendCanOtpAsync(CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.CanFormResend, null, Step, ct);

    public Task<OperationResult<PortalFormDto>> SubmitCanRegistrationAsync(CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.CanFormSubmit, null, Step, ct);

    public Task<bool> IsFormOpenAsync(PortalFormMap map, CancellationToken ct) =>
        CallAsync<bool>(RobotCommands.FormIsOpen, new RobotMapArg(map), Quick, ct);

    public Task<OperationResult<PortalFormDto>> OpenServiceFormAsync(PortalFormMap map, IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.FormOpen, new RobotMapProfileArg(map, profile, saved), Step, ct);

    public Task<OperationResult<PortalFormDto>> OpenSavedApplicationAsync(PortalFormMap map, string serviceCode, string? applicantName, CancellationToken ct, int? pick = null) =>
        ResultAsync<PortalFormDto>(RobotCommands.FormSaved, new RobotSavedArg(map, serviceCode, applicantName, pick), Long, ct);

    public Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseServiceFormOptionAsync(PortalFormMap map, string field, string value, CancellationToken ct) =>
        ResultAsync<IReadOnlyList<PortalFormFieldDto>>(RobotCommands.FormChoose, new RobotChooseArg(map, field, value), Step, ct);

    public Task<OperationResult<PortalFormDto>> FillServiceFormAsync(PortalFormMap map, IReadOnlyDictionary<string, string> values, CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.FormFill, new RobotValuesArg(map, values), Long, ct);

    public Task<OperationResult<PortalFormDto>> SubmitServiceFormAsync(PortalFormMap map, CancellationToken ct) =>
        ResultAsync<PortalFormDto>(RobotCommands.FormSubmit, new RobotMapArg(map), Step, ct);

    public Task<OperationResult<UploadPageState>> ReadUploadPageAsync(CancellationToken ct) =>
        ResultAsync<UploadPageState>(RobotCommands.UploadRead, null, Step, ct);

    public Task<OperationResult<string>> UploadDocumentAsync(string portalText, string number, IReadOnlyList<RobotFile> files, string? crop, CancellationToken ct) =>
        ResultAsync<string>(RobotCommands.UploadDocument, new RobotUploadArg(portalText, number, files, crop), Long, ct);

    public Task<OperationResult<RobotPreview>> PreviewDocumentAsync(IReadOnlyList<RobotFile> files, string? portalText, string? crop, bool raw, CancellationToken ct) =>
        ResultAsync<RobotPreview>(RobotCommands.UploadPreview, new RobotPreviewArg(files, portalText, crop, raw), Step, ct);

    public Task<OperationResult<string>> ProceedToPaymentAsync(CancellationToken ct) =>
        ResultAsync<string>(RobotCommands.Payment, null, Long, ct);

    public Task<OperationResult<(string Message, byte[] Receipt)>> PayByCashAsync(CancellationToken ct) =>
        ResultAsync<(string Message, byte[] Receipt)>(RobotCommands.PayCash, null, Long, ct);

    public Task<OperationResult<(byte[] Content, string FileName)>> DownloadSelfDeclarationAsync(CancellationToken ct) =>
        ResultAsync<(byte[] Content, string FileName)>(RobotCommands.SelfDeclaration, null, Long, ct);
}
