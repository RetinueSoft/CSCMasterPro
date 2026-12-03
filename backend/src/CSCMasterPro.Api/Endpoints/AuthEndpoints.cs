using System.Security.Claims;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Security;

namespace CSCMasterPro.Api.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/login", async (LoginRequest request, AuthService service, CancellationToken ct) =>
            (await service.LoginAsync(request, ct)).ToHttpResult()).AllowAnonymous();
    }

    /// The logged-in user's id from the JWT (set by JwtTokenGenerator).
    public static Guid UserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst("UserId")?.Value, out var id) ? id
            : throw new InvalidOperationException("No UserId claim; the endpoint must require authorization.");
}
