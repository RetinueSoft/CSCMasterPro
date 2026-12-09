using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;
using CSCMasterPro.Api.Agents;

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

        // Every shop PC has its own agent, with its own key, folder and robot. Listed for the operator's shop:
        // the ones with a key of their own (online or not) and legacy agents (old shared key) that are online.
        group.MapGet("/agents", async (AgentKeys keys, AgentConnections connections, CurrentAgent current, CancellationToken ct) =>
        {
            var rows = await keys.ListAsync(current.ShopKey, ct);
            var online = connections.All(current.ShopKey);
            var list = rows.Select(r =>
            {
                var o = online.FirstOrDefault(e => e.Id == r.Id);
                return new AgentSummary(r.Id, r.Name, o?.Info.MachineName ?? r.LastMachine, o is not null, o?.Info.Folder ?? r.LastFolder,
                    o?.Info.Version ?? r.LastVersion, o?.Info.HasEdge ?? false, false, r.RevokedAt is not null, r.LastSeenAt);
            }).ToList();
            list.AddRange(online.Where(e => rows.All(r => r.Id != e.Id)).Select(e =>
                new AgentSummary(e.Id, e.Label, e.Info.MachineName, true, e.Info.Folder, e.Info.Version, e.Info.HasEdge, e.Legacy, false, e.Since)));
            return Results.Ok(list);
        });

        // A key of its own for one more shop PC (shown once; typed into that PC's agent or used as the installer key).
        group.MapPost("/agents", async (CreateAgentRequest r, HttpContext http, AgentKeys keys, CurrentAgent current, CancellationToken ct) =>
            string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 80
                ? Results.BadRequest(new { error = "Give the PC a short name, for example Counter 1." })
                : Results.Ok(await keys.CreateAgentAsync(r.Name, http.User.UserId(), ct, current.ShopKey)))
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        group.MapPut("/agents/{id:guid}", async (Guid id, RenameAgentRequest r, HttpContext http, AgentKeys keys, CancellationToken ct) =>
            (await keys.RenameAsync(id, r.Name ?? "", http.User.UserId(), ct)).ToHttpResult())
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // Revoke: this PC's key stops working at once and the agent is dropped; other PCs are not touched.
        group.MapDelete("/agents/{id:guid}", async (Guid id, HttpContext http, AgentKeys keys, AgentConnections connections, CancellationToken ct) =>
        {
            var done = await keys.RevokeAsync(id, http.User.UserId(), ct);
            if (done.Status == ResultStatus.Success) connections.Revoke(id);
            return done.ToHttpResult();
        }).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // Delete a revoked PC's key record for good.
        group.MapDelete("/agents/{id:guid}/permanent", async (Guid id, HttpContext http, AgentKeys keys, CancellationToken ct) =>
            (await keys.DeleteAsync(id, http.User.UserId(), ct)).ToHttpResult())
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // The images folder of one agent (on its own PC).
        group.MapPut("/agents/{id:guid}/folder", async (Guid id, SetAgentFolderRequest r, IShopAgent agent, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(r.Folder)) return Results.BadRequest(new { error = "Type a folder, for example D:\\CSC Applications." });
            var target = agent.ForAgent(id);
            if (!target.Status.Online) return Results.BadRequest(new { error = "That Shop Agent is not connected." });
            var info = await target.SetFolderAsync(r.Folder.Trim(), ct);
            return info.FolderWritable
                ? Results.Ok(target.Status)
                : Results.BadRequest(new { error = $"The agent cannot write to {info.Folder}. Pick another folder." });
        }).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // A new key for the agent (shown once). Agents using the old key stop at their next connect.
        group.MapPost("/key", async (HttpContext http, AgentKeys keys, CancellationToken ct) =>
            Results.Ok(new AgentKeyResponse(await keys.CreateAsync(http.User.UserId(), ct))))
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));

        // The Shop Agent installer (Config > Storage > Download): what is there, and the file.
        group.MapGet("/installer/info", (AgentInstaller installer) => Results.Ok(installer.Info()))
            .RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));
        // The download itself: an admin asks for a short-lived link (ticket); the browser then downloads
        // the file by it, streamed straight to disk (resumable), not through the web app's memory.
        group.MapPost("/installer/ticket", (AgentInstaller installer, AgentInstallerTickets tickets) =>
        {
            var path = installer.GetPath();
            return path.Status == ResultStatus.Success ? Results.Ok(new { ticket = tickets.Issue() }) : path.ToHttpResult();
        }).RequireAuthorization(p => p.RequireRole(nameof(UserRole.Admin)));
        group.MapGet("/installer/file", (string? ticket, AgentInstaller installer, AgentInstallerTickets tickets) =>
        {
            if (!tickets.IsValid(ticket)) return Results.Json(new { error = "This download link has expired. Press Download again." }, statusCode: 401);
            var path = installer.GetPath();
            return path.Status == ResultStatus.Success
                ? Results.File(path.Value!, "application/vnd.microsoft.portable-executable", AgentInstaller.FileName, enableRangeProcessing: true)
                : path.ToHttpResult();
        }).AllowAnonymous();
        // (kept for older pages) the file through the logged-in request
        group.MapGet("/installer", (AgentInstaller installer) =>
        {
            var path = installer.GetPath();
            return path.Status == ResultStatus.Success
                ? Results.File(path.Value!, "application/vnd.microsoft.portable-executable", AgentInstaller.FileName, enableRangeProcessing: true)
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
