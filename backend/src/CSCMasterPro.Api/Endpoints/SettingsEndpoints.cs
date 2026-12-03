using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Settings;

namespace CSCMasterPro.Api.Endpoints;

/// Config page (admin only). No endpoint returns a password or a full account number.
public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/settings").RequireAuthorization(p => p.RequireRole("Admin"));

        group.MapGet("/portals", () => Results.Ok(PortalCatalog.All));

        group.MapGet("/portal-accounts", async (SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.ListPortalAccountsAsync(ct)));
        group.MapPost("/portal-accounts", async (PortalAccountSaveRequest r, HttpContext http, SettingsService s, CancellationToken ct) =>
            (await s.SavePortalAccountAsync(null, r, http.User.UserId(), ct)).ToHttpResult());
        group.MapPut("/portal-accounts/{id:guid}", async (Guid id, PortalAccountSaveRequest r, HttpContext http, SettingsService s, CancellationToken ct) =>
            (await s.SavePortalAccountAsync(id, r, http.User.UserId(), ct)).ToHttpResult());
        group.MapDelete("/portal-accounts/{id:guid}", async (Guid id, HttpContext http, SettingsService s, CancellationToken ct) =>
            (await s.DeletePortalAccountAsync(id, http.User.UserId(), ct)).ToHttpResult());

        group.MapGet("/payment-accounts", async (SettingsService s, CancellationToken ct) =>
            Results.Ok(await s.ListPaymentAccountsAsync(ct)));
        group.MapPost("/payment-accounts", async (PaymentAccountSaveRequest r, HttpContext http, SettingsService s, CancellationToken ct) =>
            (await s.SavePaymentAccountAsync(null, r, http.User.UserId(), ct)).ToHttpResult());
        group.MapPut("/payment-accounts/{id:guid}", async (Guid id, PaymentAccountSaveRequest r, HttpContext http, SettingsService s, CancellationToken ct) =>
            (await s.SavePaymentAccountAsync(id, r, http.User.UserId(), ct)).ToHttpResult());
        group.MapDelete("/payment-accounts/{id:guid}", async (Guid id, HttpContext http, SettingsService s, CancellationToken ct) =>
            (await s.DeletePaymentAccountAsync(id, http.User.UserId(), ct)).ToHttpResult());
    }
}
