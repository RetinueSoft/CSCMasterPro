using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Customers;

namespace CSCMasterPro.Api.Endpoints;

public static class CustomerEndpoints
{
    public static void MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/customers").RequireAuthorization();

        group.MapGet("/", async (string? search, CustomerService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(search, ct)));

        group.MapGet("/{id:guid}", async (Guid id, CustomerService service, CancellationToken ct) =>
            (await service.GetAsync(id, ct)).ToHttpResult());

        group.MapPost("/", async (CustomerSaveRequest request, HttpContext http, CustomerService service, CancellationToken ct) =>
            (await service.CreateAsync(request, http.User.UserId(), ct)).ToHttpResult());

        group.MapPut("/{id:guid}", async (Guid id, CustomerSaveRequest request, HttpContext http, CustomerService service, CancellationToken ct) =>
            (await service.UpdateAsync(id, request, http.User.UserId(), ct)).ToHttpResult());

        group.MapPost("/{id:guid}/aadhaar/reveal", async (Guid id, RevealAadhaarRequest request, HttpContext http, CustomerService service, CancellationToken ct) =>
            (await service.RevealAadhaarAsync(id, request.Reason, http.User.UserId(), ct)).ToHttpResult());

        group.MapGet("/{id:guid}/documents/{documentId:guid}/file", async (Guid id, Guid documentId, HttpContext http, CustomerService service, CancellationToken ct) =>
        {
            var result = await service.GetDocumentFileAsync(id, documentId, http.User.UserId(), ct);
            if (result.Status != ResultStatus.Success) return result.ToHttpResult();
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(result.Value.Content, result.Value.ContentType);
        });

        group.MapDelete("/{id:guid}/documents/{documentId:guid}", async (Guid id, Guid documentId, HttpContext http, CustomerService service, CancellationToken ct) =>
            (await service.DeleteDocumentAsync(id, documentId, http.User.UserId(), ct)).ToHttpResult());

        // Field keys, labels and groups for the review screen, in display order.
        app.MapGet("/api/fields", () => Results.Ok(CanonicalKeys.All)).RequireAuthorization();
    }
}
