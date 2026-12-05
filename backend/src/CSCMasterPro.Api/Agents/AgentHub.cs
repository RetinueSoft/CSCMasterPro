using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;
using Microsoft.AspNetCore.SignalR;

namespace CSCMasterPro.Api.Agents;

/// The Shop Agent connects out to this hub (/hubs/agent?key=…), so the shop PC needs no
/// open port, IIS or web server. The server then calls the agent over this connection
/// (pick a file, show an image, delete a file); the agent reports back here.
public class AgentHub(AgentConnections connections, AgentKeys keys, ApplicationService applications, ILogger<AgentHub> logger) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var key = http?.Request.Query["key"].ToString();
        if (string.IsNullOrEmpty(key)) key = http?.Request.Headers["X-Agent-Key"].ToString();
        if (!await keys.IsValidAsync(key, Context.ConnectionAborted))
        {
            logger.LogWarning("Shop Agent refused: wrong or missing key.");
            Context.Abort();
            return;
        }
        connections.Accept(Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// The agent says who it is (PC name, folder, version) after connecting and after its folder changes.
    public Task Hello(AgentInfo info)
    {
        if (!connections.IsAccepted(Context.ConnectionId)) return Task.CompletedTask;
        connections.SetInfo(Context.ConnectionId, info);
        logger.LogInformation("Shop Agent online on {Machine}, folder {Folder}.", info.MachineName, info.Folder);
        return Task.CompletedTask;
    }

    /// The operator turned an image in the agent's viewer and pressed Read again.
    public async Task<string?> Reread(Guid applicationId, Guid jobDocumentId, AgentReading reading)
    {
        if (!connections.IsAccepted(Context.ConnectionId)) return "Not connected.";
        var result = await applications.ApplyAgentRereadAsync(applicationId, jobDocumentId, reading, Context.ConnectionAborted);
        return result.Error;
    }
}

/// The connected agent (one per server for now; one per shop when multi-shop comes).
public class AgentConnections
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _accepted = [];
    private (string Id, AgentInfo? Info, DateTimeOffset Since)? _current;

    public void Accept(string connectionId)
    {
        lock (_gate)
        {
            _accepted.Add(connectionId);
            _current = (connectionId, null, DateTimeOffset.UtcNow);   // the newest agent wins
        }
    }

    public bool IsAccepted(string connectionId)
    {
        lock (_gate) return _accepted.Contains(connectionId);
    }

    public void SetInfo(string connectionId, AgentInfo info)
    {
        lock (_gate)
            if (_current is { } c && c.Id == connectionId) _current = (c.Id, info, c.Since);
    }

    public void Remove(string connectionId)
    {
        lock (_gate)
        {
            _accepted.Remove(connectionId);
            if (_current?.Id == connectionId) _current = null;
        }
    }

    public string? CurrentId
    {
        get { lock (_gate) return _current?.Id; }
    }

    public AgentStatus Status
    {
        get
        {
            lock (_gate)
                return _current is { } c
                    ? new AgentStatus(true, c.Info?.MachineName, c.Info?.Folder, c.Info?.FolderWritable ?? false, c.Info?.Version, c.Since)
                    : new AgentStatus(false, null, null, false, null, null);
        }
    }
}

/// IShopAgent over the hub connection.
public class ShopAgentGateway(IHubContext<AgentHub> hub, AgentConnections connections) : IShopAgent
{
    public AgentStatus Status => connections.Status;

    private ISingleClientProxy Agent =>
        connections.CurrentId is { } id ? hub.Clients.Client(id) : throw new InvalidOperationException("The Shop Agent is not connected.");

    public Task<AgentReading> PickAndReadAsync(AgentPickRequest request, CancellationToken ct) =>
        Agent.InvokeAsync<AgentReading>("PickAndRead", request, ct);

    public Task ViewAsync(AgentViewRequest request, CancellationToken ct) => Agent.SendAsync("View", request, ct);

    public Task DeleteAsync(string path, CancellationToken ct) => Agent.SendAsync("Delete", path, ct);

    public async Task<AgentInfo> SetFolderAsync(string folder, CancellationToken ct)
    {
        var info = await Agent.InvokeAsync<AgentInfo>("SetFolder", folder, ct);
        if (connections.CurrentId is { } id) connections.SetInfo(id, info);
        return info;
    }
}
