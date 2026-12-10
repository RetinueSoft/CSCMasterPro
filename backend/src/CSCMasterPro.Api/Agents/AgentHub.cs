using System.Security.Cryptography;
using System.Text;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;
using CSCMasterPro.Infrastructure.Robots;
using Microsoft.AspNetCore.SignalR;

namespace CSCMasterPro.Api.Agents;

/// The Shop Agents connect out to this hub (/hubs/agent?key=...&agent=...), so a shop PC needs no open port, IIS or
/// web server. Several PCs are online at once, each known by its own agent id; the server calls one agent over its
/// connection (pick a file, show an image, run a robot step) and the agent reports back here.
public class AgentHub(AgentConnections connections, AgentKeys keys, ApplicationService applications, ILogger<AgentHub> logger) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        var key = http?.Request.Query["key"].ToString();
        if (string.IsNullOrEmpty(key)) key = http?.Request.Headers["X-Agent-Key"].ToString();
        Guid? clientId = Guid.TryParse(http?.Request.Query["agent"].ToString(), out var g) ? g : null;
        var who = await keys.ResolveAsync(key, clientId, Context.ConnectionAborted);
        if (who is null)
        {
            logger.LogWarning("Shop Agent refused: wrong, revoked or missing key.");
            Context.Abort();
            return;
        }
        connections.Accept(Context.ConnectionId, who);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    /// The agent says who it is (PC name, folder, version, Edge) after connecting and after its folder changes;
    /// the server answers with the id and name it knows the agent by.
    public async Task<AgentIdentity?> Hello(AgentInfo info)
    {
        var entry = connections.Register(Context.ConnectionId, info);
        if (entry is null) return null;
        if (!entry.Legacy) await keys.TouchAsync(entry.Id, info, Context.ConnectionAborted);
        logger.LogInformation("Shop Agent {Label} online on {Machine}, folder {Folder}, robot {Robot}, Edge {Edge}.",
            entry.Label, info.MachineName, info.Folder, info.Robot, info.HasEdge);
        return new AgentIdentity(entry.Id, entry.Label);
    }

    /// The operator turned an image in the agent's viewer and pressed Read again.
    public async Task<string?> Reread(Guid applicationId, Guid jobDocumentId, AgentReading reading)
    {
        if (!connections.IsAccepted(Context.ConnectionId)) return "Not connected.";
        var result = await applications.ApplyAgentRereadAsync(applicationId, jobDocumentId, reading, Context.ConnectionAborted);
        return result.Error;
    }
}

/// The agents online now, by agent id. One agent id has one live connection (a reconnect replaces it).
/// An agent is only ever addressed by its id and only within its own shop; there is no "any agent".
public class AgentConnections
{
    public record Entry(Guid Id, string ConnectionId, AgentInfo Info, string Label, string ShopKey, bool Legacy, DateTimeOffset Since);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, ResolvedAgent> _accepted = [];   // connection -> who it proved to be
    private readonly Dictionary<Guid, Entry> _agents = [];

    public void Accept(string connectionId, ResolvedAgent who)
    {
        lock (_gate) _accepted[connectionId] = who;
    }

    public bool IsAccepted(string connectionId)
    {
        lock (_gate) return _accepted.ContainsKey(connectionId);
    }

    /// Hello: the agent goes online under its id (a per-PC key's id; a legacy agent's own id, or one made from its PC name).
    public Entry? Register(string connectionId, AgentInfo info)
    {
        lock (_gate)
        {
            if (!_accepted.TryGetValue(connectionId, out var who)) return null;
            var id = who.Id != Guid.Empty ? who.Id : new Guid(MD5.HashData(Encoding.UTF8.GetBytes("legacy:" + info.MachineName)));
            var entry = new Entry(id, connectionId, info, who.Label.Length > 0 ? who.Label : info.MachineName, who.ShopKey, who.Legacy,
                _agents.TryGetValue(id, out var old) && old.ConnectionId == connectionId ? old.Since : DateTimeOffset.UtcNow);
            _agents[id] = entry;
            return entry;
        }
    }

    public void SetInfo(Guid id, AgentInfo info)
    {
        lock (_gate)
            if (_agents.TryGetValue(id, out var e)) _agents[id] = e with { Info = info };
    }

    public void Remove(string connectionId)
    {
        lock (_gate)
        {
            _accepted.Remove(connectionId);
            foreach (var e in _agents.Values.Where(e => e.ConnectionId == connectionId).ToList()) _agents.Remove(e.Id);
        }
    }

    /// The key was revoked: the agent is dropped at once (its connection is not accepted any more).
    public void Revoke(Guid id)
    {
        lock (_gate)
        {
            _agents.Remove(id);
            foreach (var c in _accepted.Where(a => a.Value.Id == id).Select(a => a.Key).ToList()) _accepted.Remove(c);
        }
    }

    /// The agent with this id in this shop; null when it is not online or belongs to another shop.
    public Entry? Find(Guid? id, string shopKey)
    {
        if (id is not { } i) return null;
        lock (_gate) return _agents.TryGetValue(i, out var e) && e.ShopKey == shopKey ? e : null;
    }

    public IReadOnlyList<Entry> All(string shopKey)
    {
        lock (_gate) return [.. _agents.Values.Where(e => e.ShopKey == shopKey)];
    }

    public AgentStatus StatusFor(Guid? id, string shopKey) => Find(id, shopKey) is { } e
        ? new AgentStatus(true, e.Info.MachineName, e.Info.Folder, e.Info.FolderWritable, e.Info.Version, e.Since,
            e.Info.HasEdge, e.Info.Robot, e.Id, e.Label, e.Legacy)
        : new AgentStatus(false, null, null, false, null, null);
}

/// IShopAgent over the hub connection, for ONE agent: the one on the operator's PC (ICurrentAgent), or the one a
/// file belongs to (ForAgent). It never falls back to another agent.
public class ShopAgentGateway(IHubContext<AgentHub> hub, AgentConnections connections, CurrentAgent current) : IShopAgent
{
    public AgentStatus Status => connections.StatusFor(current.Id, current.ShopKey);

    public IShopAgent ForAgent(Guid agentId) =>
        new ShopAgentGateway(hub, connections, new CurrentAgent { Id = agentId, ShopKey = current.ShopKey });

    private ISingleClientProxy Agent =>
        connections.Find(current.Id, current.ShopKey) is { } e
            ? hub.Clients.Client(e.ConnectionId)
            : throw new InvalidOperationException("The Shop Agent is not connected.");

    public Task<AgentReading> PickAndReadAsync(AgentPickRequest request, CancellationToken ct) =>
        Agent.InvokeAsync<AgentReading>("PickAndRead", request, ct);

    public Task<string?> SaveAsync(AgentSaveRequest request, CancellationToken ct) =>
        Agent.InvokeAsync<string?>("Save", request, ct);

    public Task ViewAsync(AgentViewRequest request, CancellationToken ct) => Agent.SendAsync("View", request, ct);

    public Task DeleteAsync(string path, CancellationToken ct) => Agent.SendAsync("Delete", path, ct);

    public async Task<AgentInfo> SetFolderAsync(string folder, CancellationToken ct)
    {
        var info = await Agent.InvokeAsync<AgentInfo>("SetFolder", folder, ct);
        if (current.Id is { } id) connections.SetInfo(id, info);
        return info;
    }
}

/// <see cref="IRobotTransport"/> over the hub: the robot step goes to the connected Shop Agent, which runs it with
/// Playwright against Edge on the shop PC and answers with the result.
/// Which agent: only the one on the operator's own PC (<see cref="CurrentAgent"/>), within the operator's shop. Each
/// agent has its own Edge profile and login state, so several PCs work at the same time.
public class HubRobotTransport(IHubContext<AgentHub> hub, AgentConnections connections, CurrentAgent current) : IRobotTransport
{
    public async Task<RobotReply> SendAsync(RobotCommand command, TimeSpan timeout, CancellationToken ct)
    {
        if (connections.Find(current.Id, current.ShopKey) is not { } entry)
            throw new RobotUnavailableException(
                "No Shop Agent is connected on this PC. Start CSCMasterPro Agent here (tray icon near the clock), " +
                "check it says Connected, then reload the page and try again.");
        var id = entry.ConnectionId;
        var status = connections.StatusFor(current.Id, current.ShopKey);
        if (status.Online && status.Version is not null && !status.Robot)
            throw new RobotUnavailableException(
                $"The Shop Agent on {status.MachineName} (version {status.Version}) is too old to run the e-Sevai robot. " +
                "Install the new agent from Config > Storage on that PC.");

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            return await hub.Clients.Client(id).InvokeAsync<RobotReply>("Robot", command, timer.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RobotUnavailableException(
                $"The Shop Agent on {status.MachineName} did not answer in {(int)timeout.TotalSeconds} seconds. Check that its PC is on and connected.");
        }
        catch (Exception ex) when (ex is HubException or InvalidOperationException or IOException)
        {
            throw new RobotUnavailableException(
                $"The Shop Agent on {status.MachineName} was not reachable ({ex.Message.Split((char)10)[0]}). Try again in a moment.");
        }
    }
}
