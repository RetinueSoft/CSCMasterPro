using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Services;

namespace CSCMasterPro.Api.Endpoints;

public static class ServiceEndpoints
{
    public static void MapServiceEndpoints(this IEndpointRouteBuilder app)
    {
        // Dashboard and application flow: active services only.
        var group = app.MapGroup("/api/services").RequireAuthorization();

        group.MapGet("/", async (ServiceAvailabilityService s, CancellationToken ct) =>
            Results.Ok(await s.ListActiveAsync(ct)));

        group.MapGet("/{key}", async (string key, ServiceAvailabilityService s, CancellationToken ct) =>
            (await s.GetActiveAsync(key, ct)).ToHttpResult());

        // Answers in, documents needed out.
        group.MapPost("/{key}/requirements", async (string key, RequirementsRequest request, ServiceAvailabilityService s, CancellationToken ct) =>
            (await s.RequirementsAsync(key, request.Answers, ct)).ToHttpResult());

        // Config page: switch services on/off. Admin for now; to become super admin later.
        var settings = app.MapGroup("/api/settings/services").RequireAuthorization(p => p.RequireRole("Admin"));

        settings.MapGet("/", async (ServiceAvailabilityService s, CancellationToken ct) =>
            Results.Ok(await s.ListAllAsync(ct)));

        // Editor: one service's questions and documents.
        settings.MapGet("/{key}/content", async (string key, ServiceContentService s, CancellationToken ct) =>
            (await s.GetForEditAsync(key, ct)).ToHttpResult());
        settings.MapPut("/{key}/content", async (string key, ServiceContentSaveRequest r, HttpContext http, ServiceContentService s, CancellationToken ct) =>
            (await s.SaveAsync(key, r, http.User.UserId(), ct)).ToHttpResult());
        app.MapGet("/api/settings/document-owners", () =>
                Results.Ok(DocumentOwners.Labels.Select(kv => new DocumentOwnerInfo(kv.Key, kv.Value))))
            .RequireAuthorization(p => p.RequireRole("Admin"));

        settings.MapPut("/{key}", async (string key, SetServiceActiveRequest r, HttpContext http, ServiceAvailabilityService s, CancellationToken ct) =>
            (await s.SetActiveAsync(key, r.IsActive, http.User.UserId(), ct)).ToHttpResult());
    }
}
