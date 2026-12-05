using CSCMasterPro.Domain.Common;
using CSCMasterPro.Infrastructure.Robots;
using CSCMasterPro.Infrastructure.Security;

namespace CSCMasterPro.Infrastructure.Applications;

/// The CAN step of an application on the portal: search by the applicant's Aadhaar,
/// pick one of the CANs found (saved on the application), or register a new CAN.
public class CanStepService(ApplicationService applications, PortalRobotService robot, AadhaarDisplay? display = null)
{
    private const string Portal = "tn.esevai";

    public async Task<OperationResult<CanSearchResult>> SearchAsync(Guid applicationId, string? typedAadhaar, Guid userId, CancellationToken ct)
    {
        var aadhaar = await applications.AadhaarForCanSearchAsync(applicationId, typedAadhaar, userId, ct);
        if (aadhaar.Status != ResultStatus.Success)
            return new() { Status = aadhaar.Status, Error = aadhaar.Error, FieldErrors = aadhaar.FieldErrors };
        var showFull = display is not null && await display.ShowFullAsync(ct);
        return await robot.SearchCanAsync(Portal, aadhaar.Value!, ct, maskAadhaar: !showFull);
    }

    public async Task<OperationResult<RobotStatus>> SelectAsync(Guid applicationId, int index, CancellationToken ct)
    {
        var can = robot.LastCanResult?.Rows.ElementAtOrDefault(index)?.CanNumber;
        var selected = await robot.SelectCanAsync(Portal, index, ct);
        if (selected.Status == ResultStatus.Success) await applications.SaveCanAsync(applicationId, can, ct);
        return selected;
    }

    public Task<OperationResult<RobotStatus>> RegisterAsync(CancellationToken ct) => robot.RegisterCanAsync(Portal, ct);
}
