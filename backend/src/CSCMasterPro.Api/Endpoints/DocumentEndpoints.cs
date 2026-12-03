using CSCMasterPro.Infrastructure.Documents;

namespace CSCMasterPro.Api.Endpoints;

public static class DocumentEndpoints
{
    public record AadhaarQrRequest(string QrText);

    public static void MapDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/documents").RequireAuthorization();

        // One image per call (photo or scanner output). Returns the fields for review
        // and a scanId to attach when the customer is saved.
        group.MapPost("/scan", async (IFormFile file, HttpContext http, DocumentIntakeService service, CancellationToken ct) =>
        {
            if (file.Length > DocumentIntakeService.MaxBytes)
                return Results.BadRequest(new { error = "The file is larger than 15 MB." });
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            var result = await service.ScanAsync(memory.ToArray(), file.FileName, file.ContentType, http.User.UserId(), ct);
            return result.ToHttpResult();
        }).DisableAntiforgery();   // JWT in a header, no cookies: antiforgery does not apply

        // Text typed in by a handheld QR scanner.
        group.MapPost("/aadhaar-qr", (AadhaarQrRequest request, DocumentIntakeService service) =>
            service.ScanQrText(request.QrText).ToHttpResult());
    }
}
