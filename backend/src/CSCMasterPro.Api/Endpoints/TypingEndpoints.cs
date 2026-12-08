using CSCMasterPro.Infrastructure.Typing;

namespace CSCMasterPro.Api.Endpoints;

public static class TypingEndpoints
{
    public static void MapTypingEndpoints(this IEndpointRouteBuilder app)
    {
        // English-to-Tamil typing: Tamil spellings for the word being typed (last one: as typed).
        app.MapGet("/api/typing/tamil", async (string? text, TamilTypingService s, CancellationToken ct) =>
            (await s.SuggestAsync(text, ct)).ToHttpResult()).RequireAuthorization();
    }
}
