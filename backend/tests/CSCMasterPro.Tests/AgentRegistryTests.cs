using CSCMasterPro.Api.Agents;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Robots;
using Microsoft.AspNetCore.SignalR;

namespace CSCMasterPro.Tests;

/// Several Shop Agents online at once, each known by its own id: a command for one PC never reaches another;
/// a revoked key cannot connect; the old shared key still works.
public class AgentRegistryTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    private static AgentInfo Info(string machine, string folder) => new(machine, folder, true, "0.2.0", HasEdge: true, Robot: true);

    private static AgentConnections.Entry Online(AgentConnections c, string conn, ResolvedAgent who, AgentInfo info)
    {
        c.Accept(conn, who);
        return c.Register(conn, info)!;
    }

    [Fact]
    public async Task Two_agents_are_online_together_each_with_its_own_folder_and_key()
    {
        await using var db = _host.NewDb();
        var keys = new AgentKeys(db);
        var a = await keys.CreateAgentAsync("Counter 1", _host.UserId, default);
        var b = await keys.CreateAgentAsync("Counter 2", _host.UserId, default);
        Assert.NotEqual(a.Key, b.Key);

        var connections = new AgentConnections();
        var ra = (await keys.ResolveAsync(a.Key, Guid.NewGuid(), default))!;   // the id the agent sends is ignored: the key has its own
        var rb = (await keys.ResolveAsync(b.Key, null, default))!;
        Assert.Equal(a.Id, ra.Id);
        Assert.Equal(b.Id, rb.Id);
        Online(connections, "conn-a", ra, Info("PC-A", @"D:\A"));
        Online(connections, "conn-b", rb, Info("PC-B", @"E:\B"));

        Assert.Equal(@"D:\A", connections.StatusFor(a.Id, "main").Folder);
        Assert.Equal(@"E:\B", connections.StatusFor(b.Id, "main").Folder);
        Assert.Equal("Counter 2", connections.StatusFor(b.Id, "main").Label);
        Assert.Equal(2, connections.All("main").Count);
        Assert.False(connections.StatusFor(null, "main").Online);                // no agent named: nobody is addressed
        Assert.False(connections.StatusFor(Guid.NewGuid(), "main").Online);
        Assert.False(connections.StatusFor(a.Id, "another-shop").Online);        // another shop's operator cannot reach it
    }

    [Fact]
    public async Task A_robot_step_for_agent_A_never_reaches_agent_B()
    {
        var connections = new AgentConnections();
        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        Online(connections, "conn-a", new ResolvedAgent(idA, "A", "main", false), Info("PC-A", "a"));
        Online(connections, "conn-b", new ResolvedAgent(idB, "B", "main", false), Info("PC-B", "b"));
        var hub = new RecordingHub();

        await new HubRobotTransport(hub, connections, new CurrentAgent { Id = idA }).SendAsync(new RobotCommand("status", "{}"), TimeSpan.FromSeconds(5), default);
        await new HubRobotTransport(hub, connections, new CurrentAgent { Id = idB }).SendAsync(new RobotCommand("status", "{}"), TimeSpan.FromSeconds(5), default);
        Assert.Equal(["conn-a", "conn-b"], hub.Calls);

        // An operator whose browser named no agent, or an unknown one, reaches nobody (no "any online agent").
        hub.Calls.Clear();
        await Assert.ThrowsAsync<RobotUnavailableException>(() =>
            new HubRobotTransport(hub, connections, new CurrentAgent()).SendAsync(new RobotCommand("status", "{}"), TimeSpan.FromSeconds(5), default));
        await Assert.ThrowsAsync<RobotUnavailableException>(() =>
            new HubRobotTransport(hub, connections, new CurrentAgent { Id = Guid.NewGuid() }).SendAsync(new RobotCommand("status", "{}"), TimeSpan.FromSeconds(5), default));
        await Assert.ThrowsAsync<RobotUnavailableException>(() =>
            new HubRobotTransport(hub, connections, new CurrentAgent { Id = idA, ShopKey = "other" }).SendAsync(new RobotCommand("status", "{}"), TimeSpan.FromSeconds(5), default));
        Assert.Empty(hub.Calls);
    }

    [Fact]
    public async Task Picking_and_viewing_go_to_the_named_agent_only()
    {
        var connections = new AgentConnections();
        var idA = Guid.NewGuid();
        var idB = Guid.NewGuid();
        Online(connections, "conn-a", new ResolvedAgent(idA, "A", "main", false), Info("PC-A", "a"));
        Online(connections, "conn-b", new ResolvedAgent(idB, "B", "main", false), Info("PC-B", "b"));
        var hub = new RecordingHub();
        var onB = new ShopAgentGateway(hub, connections, new CurrentAgent { Id = idB });
        await onB.DeleteAsync(@"E:\B\x.jpg", default);
        await onB.ForAgent(idA).DeleteAsync(@"D:\A\y.jpg", default);       // a file owned by A is deleted by A
        Assert.Equal(["conn-b", "conn-a"], hub.Calls);
        Assert.False(new ShopAgentGateway(hub, connections, new CurrentAgent()).Status.Online);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ShopAgentGateway(hub, connections, new CurrentAgent()).DeleteAsync("x", default));
    }

    [Fact]
    public async Task A_revoked_key_cannot_connect_and_a_connected_agent_is_dropped()
    {
        await using var db = _host.NewDb();
        var keys = new AgentKeys(db);
        var a = await keys.CreateAgentAsync("Counter 1", _host.UserId, default);
        var b = await keys.CreateAgentAsync("Counter 2", _host.UserId, default);
        var connections = new AgentConnections();
        Online(connections, "conn-a", (await keys.ResolveAsync(a.Key, null, default))!, Info("PC-A", "a"));
        Online(connections, "conn-b", (await keys.ResolveAsync(b.Key, null, default))!, Info("PC-B", "b"));

        Assert.Equal(Domain.Common.ResultStatus.Success, (await keys.RevokeAsync(a.Id, _host.UserId, default)).Status);
        connections.Revoke(a.Id);

        Assert.Null(await keys.ResolveAsync(a.Key, null, default));          // cannot connect again
        Assert.False(connections.IsAccepted("conn-a"));                       // and the live connection is not accepted any more
        Assert.False(connections.StatusFor(a.Id, "main").Online);
        Assert.True(connections.StatusFor(b.Id, "main").Online);              // the other PC is not touched
        Assert.NotNull(await keys.ResolveAsync(b.Key, null, default));
    }

    [Fact]
    public async Task The_old_shared_key_still_works_as_a_legacy_agent_per_pc()
    {
        await using var db = _host.NewDb();
        var keys = new AgentKeys(db);
        var shared = await keys.CreateAsync(_host.UserId, default);
        var own = await keys.CreateAgentAsync("Counter 1", _host.UserId, default);

        var withId = Guid.NewGuid();
        var legacy = (await keys.ResolveAsync(shared, withId, default))!;
        Assert.True(legacy.Legacy);
        Assert.Equal(withId, legacy.Id);                                       // a new agent sends its own id
        var noId = (await keys.ResolveAsync(shared, null, default))!;          // an agent from before ids
        Assert.Equal(Guid.Empty, noId.Id);

        var connections = new AgentConnections();
        var x = Online(connections, "c1", noId, Info("OLD-PC-1", "a"));
        var y = Online(connections, "c2", noId, Info("OLD-PC-2", "b"));
        Assert.NotEqual(x.Id, y.Id);                                           // told apart by PC name: both stay online
        Assert.Equal(2, connections.All("main").Count);
        Assert.True(x.Legacy);

        Assert.Null(await keys.ResolveAsync(shared + "x", null, default));
        Assert.False((await keys.ResolveAsync(own.Key, null, default))!.Legacy);
        var list = await keys.ListAsync("main", default);
        Assert.Single(list);                                                   // legacy agents have no row
        Assert.DoesNotContain(own.Key, list[0].KeyHash);                       // only the hash is kept
    }

    [Fact]
    public async Task Agents_can_be_renamed_and_a_reconnect_replaces_the_old_connection()
    {
        await using var db = _host.NewDb();
        var keys = new AgentKeys(db);
        var a = await keys.CreateAgentAsync("Counter 1", _host.UserId, default);
        Assert.Equal(Domain.Common.ResultStatus.Success, (await keys.RenameAsync(a.Id, "Front desk", _host.UserId, default)).Status);
        var who = (await keys.ResolveAsync(a.Key, null, default))!;
        Assert.Equal("Front desk", who.Label);

        var connections = new AgentConnections();
        Online(connections, "old", who, Info("PC-A", "a"));
        Online(connections, "new", who, Info("PC-A", "a"));                    // network drop + reconnect
        Assert.Equal("new", connections.Find(a.Id, "main")!.ConnectionId);
        connections.Remove("old");                                             // the old connection's late disconnect
        Assert.True(connections.StatusFor(a.Id, "main").Online);
    }

    /// An IHubContext that records which connection each call went to.
    private sealed class RecordingHub : IHubContext<AgentHub>
    {
        public List<string> Calls = [];
        public IHubClients Clients => new RecordingClients(this);
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class RecordingClients(RecordingHub hub) : IHubClients
        {
            public IClientProxy All => throw new NotSupportedException();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
            public ISingleClientProxy Client(string connectionId) => new Proxy(hub, connectionId);
            IClientProxy IHubClients<IClientProxy>.Client(string connectionId) => new Proxy(hub, connectionId);
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw new NotSupportedException();
            public IClientProxy Group(string groupName) => throw new NotSupportedException();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw new NotSupportedException();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw new NotSupportedException();
            public IClientProxy User(string userId) => throw new NotSupportedException();
            public IClientProxy Users(IReadOnlyList<string> userIds) => throw new NotSupportedException();
        }

        private sealed class Proxy(RecordingHub hub, string connection) : ISingleClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default) { hub.Calls.Add(connection); return Task.CompletedTask; }
            public Task<T> InvokeCoreAsync<T>(string method, object?[] args, CancellationToken ct = default)
            {
                hub.Calls.Add(connection);
                return Task.FromResult((T)(object)new RobotReply("null"));
            }
        }
    }
}
