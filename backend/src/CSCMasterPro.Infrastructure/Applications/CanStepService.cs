using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Robots;
using CSCMasterPro.Infrastructure.Security;

namespace CSCMasterPro.Infrastructure.Applications;

/// The CAN step of an application on the portal: search by the applicant's Aadhaar, pick
/// one of the CANs found (confirmed with the citizen's OTP), or register a new CAN through
/// the form in the app (checked by the operator, OTP, then Register when the operator says).
public class CanStepService(ApplicationService applications, IPortalRobot robot, AadhaarDisplay? display = null)
{
    private const string Portal = "tn.esevai";

    public async Task<OperationResult<CanSearchResult>> SearchAsync(Guid applicationId, string? typedAadhaar, Guid userId, CancellationToken ct)
    {
        var aadhaar = await applications.AadhaarForCanSearchAsync(applicationId, typedAadhaar, userId, ct);
        if (aadhaar.Status != ResultStatus.Success)
            return new() { Status = aadhaar.Status, Error = aadhaar.Error, FieldErrors = aadhaar.FieldErrors };
        if (await ToCanPageAsync(applicationId, ct, searchPage: true) is { } problem) return new() { Status = ResultStatus.Conflict, Error = problem };
        var showFull = display is not null && await display.ShowFullAsync(ct);
        return await robot.SearchCanAsync(Portal, aadhaar.Value!, ct, maskAadhaar: !showFull);
    }

    /// The robot's window may have moved on (a CAN was picked and the application form is
    /// open): open the service again to get back to the CAN page. Null when it is there.
    /// searchPage: the search page itself (leaving the registration form if it is open).
    private async Task<string?> ToCanPageAsync(Guid applicationId, CancellationToken ct, bool searchPage = false)
    {
        var place = await robot.CanPlaceAsync(Portal, ct);
        if (place == "search" || place == "register" && !searchPage) return null;
        if (place == "register" && await robot.BackToCanSearchAsync(Portal, ct)) return null;
        var app = await applications.GetAsync(applicationId, ct);
        if (app.Status != ResultStatus.Success) return app.Error;
        var opened = await robot.OpenServiceAsync(Portal, app.Value!.ServiceCode, app.Value.ServiceName, ct);
        if (opened.Status != ResultStatus.Success) return opened.Error;
        return await robot.CanPlaceAsync(Portal, ct) is "search" || !searchPage && await robot.CanPlaceAsync(Portal, ct) == "register"
            ? null
            : $"Could not get back to the CAN page: {opened.Value?.Message}";
    }

    /// Picks a CAN. When the portal asks the citizen's OTP, the result says WaitingForOtp.
    public async Task<OperationResult<RobotStatus>> SelectAsync(Guid applicationId, int index, Guid userId, CancellationToken ct)
    {
        var picked = (await robot.LastCanResultAsync(ct))?.Rows.ElementAtOrDefault(index);
        var can = picked?.CanNumber;
        // The CAN list may show the CAN's mobile number (when not masked): kept for the application.
        if (picked is not null)
            foreach (var cell in picked.Cells)
                if (ApplicationService.CleanMobile(cell) is { } m && cell.Trim().Length <= 14)
                {
                    await applications.MobileFromPortalAsync(applicationId, m, ct);
                    break;
                }
        var values = (await applications.ApplicantValuesAsync(applicationId, userId, ct)).Value ?? [];
        var selected = await robot.SelectCanAsync(Portal, index,
            values.GetValueOrDefault(CanonicalKeys.AadhaarNumber), values.GetValueOrDefault(CanonicalKeys.Dob), ct);
        if (selected is { Status: ResultStatus.Success, Value.WaitingForOtp: false })
            await applications.SaveCanAsync(applicationId, can, ct, selected.Value.AlreadyApplied);
        return selected;
    }

    public async Task<OperationResult<RobotStatus>> ConfirmSelectOtpAsync(Guid applicationId, string otp, CancellationToken ct)
    {
        var confirmed = await robot.ConfirmSelectOtpAsync(Portal, otp, ct);
        if (confirmed is { Status: ResultStatus.Success, Value.WaitingForOtp: false })
            await applications.SaveCanAsync(applicationId, await robot.SelectedCanAsync(ct), ct, confirmed.Value.AlreadyApplied);
        return confirmed;
    }

    /// Opens the portal's CAN registration form and returns it for the app: the portal's own
    /// choices, and values from the application (or what the operator checked before).
    public async Task<OperationResult<PortalFormDto>> OpenRegistrationAsync(Guid applicationId, Guid userId, CancellationToken ct)
    {
        if (await ToCanPageAsync(applicationId, ct) is { } problem)
            return new() { Status = ResultStatus.Conflict, Error = problem };
        if (await robot.CanPlaceAsync(Portal, ct) != "register")
        {
            var opened = await robot.RegisterCanAsync(Portal, ct);
            if (opened.Status != ResultStatus.Success)
                return new() { Status = opened.Status, Error = opened.Error };
        }
        var values = (await applications.ApplicantValuesAsync(applicationId, userId, ct)).Value ?? [];
        var saved = await applications.CanFormValuesAsync(applicationId, ct);
        return await robot.OpenCanFormAsync(values, saved, ct);
    }

    public Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseAsync(PortalFormChoiceRequest r, CancellationToken ct) =>
        robot.ChooseCanOptionAsync(r.Field, r.Value, ct);

    /// The operator checked the details: keep them on the application, fill the portal form
    /// and send the OTP. A masked Aadhaar in the form is replaced by the stored number.
    public async Task<OperationResult<PortalFormDto>> FillAsync(Guid applicationId, PortalFormFillRequest r, Guid userId, CancellationToken ct)
    {
        var values = r.Values.ToDictionary(v => v.Key, v => v.Value ?? "");
        await applications.SaveCanFormAsync(applicationId, values, ct);
        await applications.MobileFromPortalAsync(applicationId, values.GetValueOrDefault("mobile"), ct);   // the CAN's mobile
        var aadhaar = values.GetValueOrDefault("aadhaar")?.Replace(" ", "") ?? "";
        if (aadhaar.Length != 12 || !aadhaar.All(char.IsDigit))
        {
            var stored = (await applications.ApplicantValuesAsync(applicationId, userId, ct)).Value?.GetValueOrDefault(CanonicalKeys.AadhaarNumber);
            if (stored is not null) values["aadhaar"] = stored;
        }
        return await robot.FillCanAndSendOtpAsync(values, ct);
    }

    public Task<OperationResult<PortalFormDto>> ConfirmOtpAsync(string otp, CancellationToken ct) => robot.ConfirmCanOtpAsync(otp, ct);

    /// The operator pressed "Send OTP again" (wrong or expired OTP).
    public Task<OperationResult<PortalFormDto>> ResendOtpAsync(CancellationToken ct) => robot.ResendCanOtpAsync(ct);

    /// The operator pressed "Register on e-Sevai": only then the robot presses Register.
    /// The new CAN is saved on the application.
    public async Task<OperationResult<PortalFormDto>> SubmitRegistrationAsync(Guid applicationId, CancellationToken ct)
    {
        var done = await robot.SubmitCanRegistrationAsync(ct);
        if (done is { Status: ResultStatus.Success, Value: { Stage: "done", CanNumber: { } can } })
            await applications.SaveCanAsync(applicationId, can, ct);
        return done;
    }
}
