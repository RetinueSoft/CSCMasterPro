using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Robots;

namespace CSCMasterPro.Infrastructure.Applications;

/// The service's own application form on the portal (e.g. REV-101 Community Certificate),
/// after the CAN step: shown in the app with the portal's lists and the details the portal
/// already has (from the CAN), filled when the operator has checked it, and submitted only
/// when the operator presses "Submit on e-Sevai".
public class ServiceFormService(ApplicationService applications, IPortalRobot robot)
{
    private async Task<(PortalFormMap? Map, string? Error)> MapAsync(Guid applicationId, CancellationToken ct)
    {
        var app = await applications.GetAsync(applicationId, ct);
        if (app.Status != ResultStatus.Success) return (null, app.Error);
        return PortalFormMaps.ServiceForms.TryGetValue(app.Value!.ServiceCode, out var map)
            ? (map, null)
            : (null, $"Filling the {app.Value.ServiceCode} form is not set up yet (its form has not been recorded).");
    }

    public async Task<OperationResult<PortalFormDto>> OpenAsync(Guid applicationId, Guid userId, CancellationToken ct)
    {
        var (map, error) = await MapAsync(applicationId, ct);
        if (map is null) return OperationResult<PortalFormDto>.Invalid(error!);
        if (!await robot.IsFormOpenAsync(map, ct))
            return OperationResult<PortalFormDto>.Conflict($"The {map.Title} form is not open on e-Sevai: pick the CAN first (the form opens after it).");
        var profile = (await applications.ApplicantValuesAsync(applicationId, userId, ct)).Value ?? [];
        var saved = await applications.ServiceFormValuesAsync(applicationId, ct);
        var form = await robot.OpenServiceFormAsync(map, profile, saved, ct);
        // The service form shows the CAN's mobile number (read-only): kept for the application.
        if (form.Status == ResultStatus.Success)
            await applications.MobileFromPortalAsync(applicationId, form.Value!.Fields.FirstOrDefault(f => f.Name == "mobile")?.Value, ct);
        return form;
    }

    /// The service was already applied for with this CAN: opens the saved application on e-Sevai
    /// (Saved Application > View) and returns its form as it is, to check.
    /// pick: the row of e-Sevai's list the operator picked in the app (after "pick-saved").
    public async Task<OperationResult<PortalFormDto>> OpenSavedAsync(Guid applicationId, Guid userId, CancellationToken ct, int? pick = null)
    {
        var (map, error) = await MapAsync(applicationId, ct);
        if (map is null) return OperationResult<PortalFormDto>.Invalid(error!);
        var app = await applications.GetAsync(applicationId, ct);
        var values = (await applications.ApplicantValuesAsync(applicationId, userId, ct)).Value ?? [];
        var form = await robot.OpenSavedApplicationAsync(map, app.Value!.ServiceCode, values.GetValueOrDefault(CanonicalKeys.NameEn), ct, pick);
        if (form.Status == ResultStatus.Success)
            await applications.MobileFromPortalAsync(applicationId, form.Value!.Fields.FirstOrDefault(f => f.Name == "mobile")?.Value, ct);
        return form;
    }

    public async Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseAsync(Guid applicationId, PortalFormChoiceRequest r, CancellationToken ct)
    {
        var (map, error) = await MapAsync(applicationId, ct);
        return map is null
            ? OperationResult<IReadOnlyList<PortalFormFieldDto>>.Invalid(error!)
            : await robot.ChooseServiceFormOptionAsync(map, r.Field, r.Value, ct);
    }

    public async Task<OperationResult<PortalFormDto>> FillAsync(Guid applicationId, PortalFormFillRequest r, CancellationToken ct)
    {
        var (map, error) = await MapAsync(applicationId, ct);
        if (map is null) return OperationResult<PortalFormDto>.Invalid(error!);
        var editable = map.Fields.Where(f => !f.ReadOnly).Select(f => f.Name).ToHashSet();
        var values = r.Values.Where(v => editable.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value ?? "");
        await applications.SaveServiceFormAsync(applicationId, values, ct);
        return await robot.FillServiceFormAsync(map, values, ct);
    }

    /// Only after the operator pressed "Submit on e-Sevai" in the app.
    public async Task<OperationResult<PortalFormDto>> SubmitAsync(Guid applicationId, CancellationToken ct)
    {
        var (map, error) = await MapAsync(applicationId, ct);
        if (map is null) return OperationResult<PortalFormDto>.Invalid(error!);
        var result = await robot.SubmitServiceFormAsync(map, ct);
        if (result.Status == ResultStatus.Success && result.Value!.Stage == "done")
        {
            await applications.AdvanceAsync(applicationId, CSCMasterPro.Domain.Entities.JobStatus.Filling, ct);
            await applications.AdvanceStageAsync(applicationId, CSCMasterPro.Domain.Entities.PortalStage.ServiceApplied, ct);
        }
        return result;
    }
}
