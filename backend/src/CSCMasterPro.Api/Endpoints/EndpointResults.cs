using CSCMasterPro.Domain.Common;

namespace CSCMasterPro.Api.Endpoints;

/// Maps every OperationResult to a real HTTP status, the same way in every endpoint.
public static class EndpointResults
{
    public static IResult ToHttpResult<T>(this OperationResult<T> result) =>
        result.Status == ResultStatus.Success ? Results.Ok(result.Value) : Failure(result);

    public static IResult ToHttpResult(this OperationResult result) =>
        result.Status == ResultStatus.Success ? Results.NoContent() : Failure(result);

    private static IResult Failure(OperationResult result) => result.Status switch
    {
        ResultStatus.NotFound => Results.NotFound(new { error = result.Error }),
        ResultStatus.ValidationFailed => Results.BadRequest(new { error = result.Error, fieldErrors = result.FieldErrors }),
        ResultStatus.Unauthorized => Results.Unauthorized(),
        ResultStatus.Forbidden => Results.Json(new { error = result.Error }, statusCode: StatusCodes.Status403Forbidden),
        ResultStatus.Conflict => Results.Conflict(new { error = result.Error, fieldErrors = result.FieldErrors }),
        _ => Results.Problem(result.Error),
    };
}
