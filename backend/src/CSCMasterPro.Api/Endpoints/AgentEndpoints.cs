using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;

namespace CSCMasterPro.Api.Endpoints;

/// Shop Agent: status, its key (Config > Storage), its folder, and uploads through it.
public static class AgentEndpoints
{
    public record AgentUploadRequest(string DocumentKey, DocumentSide Side);

    /// How long the operator has to pick a file in the agent's dialog.
    private static readonly TimeSpan PickTimeout = TimeSpan.FromMinutes(5);

    public static void MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agent").RequireAuthorization();

        group.MapGet("/status", (IShopAgent agent) => Results.Ok(agent.Status));

        // A new key for the agent (shown once). Agents using the old key stop at their next connect.
        group.MapPost("/key", async (HttpContext http, AgentKeys keys, CancellationToken ct) =>
            Results.Ok(new AgentKeyResponse(await keys.CreateAsync(http.User.UserId(), ct))))
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // The Shop Agent installer (Config > Storage > Download): what is there, and the file.
        group.MapGet("/installer/info", (AgentInstaller installer) => Results.Ok(installer.Info()))
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));
        group.MapGet("/installer", (AgentInstaller installer) =>
        {
            var path = installer.GetPath();
            return path.Status == ResultStatus.Success
                ? Results.File(path.Value!, "application/vnd.microsoft.portable-executable", AgentInstaller.FileName)
                : path.ToHttpResult();
        }).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // The folder the agent keeps application images in, on the shop PC.
        group.MapPut("/folder", async (SetAgentFolderRequest r, IShopAgent agent, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(r.Folder)) return Results.BadRequest(new { error = "Type a folder, for example D:\\CSC Applications." });
            if (!agent.Status.Online) return Results.BadRequest(new { error = "The Shop Agent is not connected." });
            var info = await agent.SetFolderAsync(r.Folder.Trim(), ct);
            return info.FolderWritable
                ? Results.Ok(agent.Status)
                : Results.BadRequest(new { error = $"The agent cannot write to {info.Folder}. Pick another folder." });
        }).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        var apps = app.MapGroup("/api/applications").RequireAuthorization();

        // Upload through the agent: the file dialog opens on the shop PC; only the path comes here.
        apps.MapPost("/{id:guid}/agent/upload", async (
            Guid id, AgentUploadRequest r, HttpContext http, ApplicationService s, CancellationToken ct) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PickTimeout);
            try
            {
                return (await s.UploadFromAgentAsync(id, r.DocumentKey, r.Side, http.User.UserId(), timeout.Token)).ToHttpResult();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Results.BadRequest(new { error = "No file was picked in time. Click Upload again." });
            }
        });

        // Opens an upload kept on the shop PC in the agent's viewer window.
        apps.MapPost("/{id:guid}/files/{jobDocumentId:guid}/agent/view", async (
            Guid id, Guid jobDocumentId, ApplicationService s, CancellationToken ct) =>
            (await s.ViewOnAgentAsync(id, jobDocumentId, ct)).ToHttpResult());
    }
}
