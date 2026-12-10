using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Applications;
using CSCMasterPro.Infrastructure.Documents;

namespace CSCMasterPro.Api.Endpoints;

public static class ApplicationEndpoints
{
    /// Aadhaar: empty = use the number read from the uploaded Aadhaar.
    public record CanSearchRequest(string? Aadhaar);
    public record CanSelectRequest(int Index);
    /// Quarter turns clockwise, as the operator turned the picture on screen.
    public record RereadRequest(int QuarterTurns, bool TurnOnly = false, double Angle = 0,
        double? CropX = null, double? CropY = null, double? CropW = null, double? CropH = null);

    public static void MapApplicationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/applications").RequireAuthorization();

        group.MapGet("/", async (ApplicationService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct)));

        group.MapPost("/", async (CreateApplicationRequest r, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.CreateAsync(r, http.User.UserId(), ct)).ToHttpResult());

        group.MapGet("/{id:guid}", async (Guid id, ApplicationService s, CancellationToken ct) =>
            (await s.GetAsync(id, ct)).ToHttpResult());

        // One file into one slot; side = single / front / back. shopPcPath: where this PC's agent already
        // keeps the full picture (the browser saved it there and sends a compressed one here).
        group.MapPost("/{id:guid}/documents/{documentKey}/{side}", async (
            Guid id, string documentKey, DocumentSide side, IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] string? shopPcPath,
            HttpContext http, ApplicationService s, CancellationToken ct) =>
        {
            if (file.Length > DocumentIntakeService.MaxBytes)
                return Results.BadRequest(new { error = "The file is larger than 15 MB." });
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            return (await s.UploadAsync(id, documentKey, side, memory.ToArray(), file.FileName, file.ContentType,
                http.User.UserId(), ct, shopPcPath)).ToHttpResult();
        }).DisableAntiforgery();

        // Delete an application (the app asks the operator twice first).
        group.MapDelete("/{id:guid}", async (Guid id, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.DeleteAsync(id, http.User.UserId(), ct)).ToHttpResult());

        // The application's e-Sevai status: set by hand (a step done outside the app), and Complete
        // once the acknowledgement after payment is printed.
        group.MapPut("/{id:guid}/stage", async (Guid id, SetStageRequest r, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.SetStageAsync(id, r, http.User.UserId(), ct)).ToHttpResult());
        group.MapPost("/{id:guid}/stage/printed", async (Guid id, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.PrintedAsync(id, http.User.UserId(), ct)).ToHttpResult());

        // Step 1 done: the operator pressed Complete after all documents are uploaded.
        group.MapPost("/{id:guid}/documents/complete", async (Guid id, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.CompleteDocumentsAsync(id, http.User.UserId(), ct)).ToHttpResult());
        // The folder name on the shop PC (Print: one folder per application, named by the operator).
        group.MapPut("/{id:guid}/folder-name", async (Guid id, FolderNameRequest r, ApplicationService s, CancellationToken ct) =>
            (await s.SetFolderNameAsync(id, r.Name, ct, r.Mode, r.Exclude)).ToHttpResult());
        group.MapPut("/{id:guid}/mobile", async (Guid id, MobileRequest r, ApplicationService s, CancellationToken ct) =>
            (await s.SetMobileAsync(id, r.Mobile, ct)).ToHttpResult());

        // A scanned page with several proofs: find the cards on it, then cut the checked pieces into their slots.
        group.MapPost("/{id:guid}/scan-page/find", async (Guid id, IFormFile file, ScanPageService s, CancellationToken ct) =>
        {
            if (file.Length > DocumentIntakeService.MaxBytes)
                return Results.BadRequest(new { error = "The file is larger than 15 MB." });
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            return s.Find(memory.ToArray()).ToHttpResult();
        }).DisableAntiforgery();
        group.MapPost("/{id:guid}/scan-page/split", async (
            Guid id, IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] string pieces, HttpContext http, ScanPageService s, CancellationToken ct) =>
        {
            if (file.Length > DocumentIntakeService.MaxBytes)
                return Results.BadRequest(new { error = "The file is larger than 15 MB." });
            List<PagePiece>? list;
            try { list = System.Text.Json.JsonSerializer.Deserialize<List<PagePiece>>(pieces, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "The pieces could not be read." }); }
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            return (await s.SplitAsync(id, memory.ToArray(), list ?? [], http.User.UserId(), ct)).ToHttpResult();
        }).DisableAntiforgery();

        // Print services: the pieces cut out and turned, sent back as pictures to lay out and print (not stored).
        group.MapPost("/{id:guid}/scan-page/cut", async (
            Guid id, IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] string pieces, ScanPageService s, CancellationToken ct) =>
        {
            if (file.Length > DocumentIntakeService.MaxBytes)
                return Results.BadRequest(new { error = "The file is larger than 15 MB." });
            List<PagePiece>? list;
            try { list = System.Text.Json.JsonSerializer.Deserialize<List<PagePiece>>(pieces, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(new { error = "The pieces could not be read." }); }
            using var memory = new MemoryStream();
            await file.CopyToAsync(memory, ct);
            var cut = s.CutForPrint(memory.ToArray(), list ?? []);
            return cut.Status == ResultStatus.Success
                ? Results.Ok(new { pieces = cut.Value!.Select(Convert.ToBase64String) })
                : cut.ToHttpResult();
        }).DisableAntiforgery();

        group.MapDelete("/{id:guid}/documents/{documentKey}/{side}", async (
            Guid id, string documentKey, DocumentSide side, ApplicationService s, CancellationToken ct) =>
            (await s.RemoveAsync(id, documentKey, side, ct)).ToHttpResult());

        // CAN step on the portal: search by Aadhaar, pick a row, or register a new CAN.
        group.MapPost("/{id:guid}/can/search", async (Guid id, CanSearchRequest r, HttpContext http, CanStepService s, CancellationToken ct) =>
            (await s.SearchAsync(id, r.Aadhaar, http.User.UserId(), ct)).ToHttpResult());
        group.MapPost("/{id:guid}/can/select", async (Guid id, CanSelectRequest r, HttpContext http, CanStepService s, CancellationToken ct) =>
            (await s.SelectAsync(id, r.Index, http.User.UserId(), ct)).ToHttpResult());
        // The citizen's OTP for the picked CAN, typed by the operator.
        group.MapPost("/{id:guid}/can/select/otp", async (Guid id, OtpRequest r, CanStepService s, CancellationToken ct) =>
            (await s.ConfirmSelectOtpAsync(id, r.Otp, ct)).ToHttpResult());

        // CAN registration through the form in the app: open (portal choices + application
        // values), change a list, fill + send OTP, confirm OTP, Register (operator's button).
        group.MapPost("/{id:guid}/can/register", async (Guid id, HttpContext http, CanStepService s, CancellationToken ct) =>
            (await s.OpenRegistrationAsync(id, http.User.UserId(), ct)).ToHttpResult());
        group.MapPost("/{id:guid}/can/register/choose", async (PortalFormChoiceRequest r, CanStepService s, CancellationToken ct) =>
            (await s.ChooseAsync(r, ct)).ToHttpResult());
        group.MapPost("/{id:guid}/can/register/fill", async (Guid id, PortalFormFillRequest r, HttpContext http, CanStepService s, CancellationToken ct) =>
            (await s.FillAsync(id, r, http.User.UserId(), ct)).ToHttpResult());
        group.MapPost("/{id:guid}/can/register/otp", async (OtpRequest r, CanStepService s, CancellationToken ct) =>
            (await s.ConfirmOtpAsync(r.Otp, ct)).ToHttpResult());
        group.MapPost("/{id:guid}/can/register/otp/resend", async (CanStepService s, CancellationToken ct) =>
            (await s.ResendOtpAsync(ct)).ToHttpResult());
        group.MapPost("/{id:guid}/can/register/submit", async (Guid id, CanStepService s, CancellationToken ct) =>
            (await s.SubmitRegistrationAsync(id, ct)).ToHttpResult());

        // The service's own application form on e-Sevai (after the CAN): open (portal lists and
        // the details e-Sevai already has), change a list, fill, Submit (operator's button).
        group.MapPost("/{id:guid}/service-form", async (Guid id, HttpContext http, ServiceFormService s, CancellationToken ct) =>
            (await s.OpenAsync(id, http.User.UserId(), ct)).ToHttpResult());
        // Already applied with this CAN: open the saved application (row: the one picked in the app).
        group.MapPost("/{id:guid}/service-form/saved", async (Guid id, int? row, HttpContext http, ServiceFormService s, CancellationToken ct) =>
            (await s.OpenSavedAsync(id, http.User.UserId(), ct, row)).ToHttpResult());
        group.MapPost("/{id:guid}/service-form/choose", async (Guid id, PortalFormChoiceRequest r, ServiceFormService s, CancellationToken ct) =>
            (await s.ChooseAsync(id, r, ct)).ToHttpResult());
        group.MapPost("/{id:guid}/service-form/fill", async (Guid id, PortalFormFillRequest r, ServiceFormService s, CancellationToken ct) =>
            (await s.FillAsync(id, r, ct)).ToHttpResult());
        group.MapPost("/{id:guid}/service-form/submit", async (Guid id, ServiceFormService s, CancellationToken ct) =>
            (await s.SubmitAsync(id, ct)).ToHttpResult());

        // Step 5: the application's documents onto e-Sevai's upload page (payment stays with the operator).
        group.MapGet("/{id:guid}/portal-documents", async (Guid id, HttpContext http, PortalDocumentService s, CancellationToken ct) =>
            (await s.PlanAsync(id, http.User.UserId(), ct)).ToHttpResult());
        group.MapGet("/{id:guid}/portal-documents/preview", async (Guid id, string ids, string? doc, string? crop, bool? raw, PortalDocumentService s, CancellationToken ct) =>
        {
            var list = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToList();
            var result = await s.PreviewAsync(id, list, doc, crop, raw == true, ct);
            return result.Status == ResultStatus.Success && result.Value!.Content is { } picture
                ? Results.File(picture, result.Value.ContentType)
                : result.ToHttpResult();
        });
        group.MapGet("/{id:guid}/portal-documents/self-declaration", async (Guid id, HttpContext http, PortalDocumentService s, CancellationToken ct) =>
        {
            var result = await s.SelfDeclarationAsync(id, http.User.UserId(), ct);
            return result.Status == ResultStatus.Success
                ? Results.File(result.Value.Content, result.Value.ContentType)
                : result.ToHttpResult();
        });
        // The operator pressed "Pay by Cash on e-Sevai": the robot pays; e-Sevai's result page comes
        // back as a picture (PNG, base64) to print, with its message.
        group.MapPost("/{id:guid}/portal-documents/pay", async (Guid id, HttpContext http, PortalDocumentService s, CancellationToken ct) =>
        {
            var result = await s.PayAsync(id, http.User.UserId(), ct);
            return result.Status != ResultStatus.Success
                ? result.ToHttpResult()
                : Results.Ok(new { message = result.Value.Message, receipt = Convert.ToBase64String(result.Value.Receipt) });
        });
        group.MapPost("/{id:guid}/portal-documents/upload", async (Guid id, PortalUploadRequest r, HttpContext http, PortalDocumentService s, CancellationToken ct) =>
            (await s.UploadAsync(id, r, http.User.UserId(), ct)).ToHttpResult());

        // The operator's corrections to what was read from one upload.
        group.MapPut("/{id:guid}/files/{jobDocumentId:guid}/fields", async (
            Guid id, Guid jobDocumentId, CorrectFieldsRequest r, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.CorrectFieldsAsync(id, jobDocumentId, r, http.User.UserId(), ct)).ToHttpResult());

        // Read one upload again after the operator turned it upright.
        group.MapPost("/{id:guid}/files/{jobDocumentId:guid}/reread", async (
            Guid id, Guid jobDocumentId, RereadRequest r, ApplicationService s, CancellationToken ct) =>
            (await s.RereadAsync(id, jobDocumentId, r.QuarterTurns, ct, r.TurnOnly, r.Angle, CropBox.From(r.CropX, r.CropY, r.CropW, r.CropH))).ToHttpResult());

        // Show the full Aadhaar of one upload once (reason required, audited).
        group.MapPost("/{id:guid}/files/{jobDocumentId:guid}/aadhaar/reveal", async (
            Guid id, Guid jobDocumentId, RevealAadhaarRequest r, HttpContext http, ApplicationService s, CancellationToken ct) =>
            (await s.RevealUploadAadhaarAsync(id, jobDocumentId, r.Reason, http.User.UserId(), ct)).ToHttpResult());

        group.MapGet("/{id:guid}/files/{jobDocumentId:guid}", async (
            Guid id, Guid jobDocumentId, HttpContext http, ApplicationService s, CancellationToken ct) =>
        {
            var result = await s.GetFileAsync(id, jobDocumentId, http.User.UserId(), ct);
            if (result.Status != ResultStatus.Success) return result.ToHttpResult();
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(result.Value.Content, result.Value.ContentType);
        });
    }
}
