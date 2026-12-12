using System.Reflection;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Robots;
using Microsoft.AspNetCore.SignalR.Client;

namespace CSCMasterPro.Agent;

/// The agent's one outgoing connection to the server (SignalR over HTTPS / WebSocket).
/// The server calls PickAndRead, View, Delete, SetFolder and Robot over it; nothing listens on this PC.
public sealed class AgentConnection : IAsyncDisposable
{
    private readonly AgentSettings _settings;
    private readonly HubConnection _hub;
    private readonly RobotCommandHost _robot;
    private readonly CancellationTokenSource _stop = new();

    public event Action<string>? StateChanged;
    public string State { get; private set; } = "Starting…";

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public AgentConnection(AgentSettings settings, IAgentUi ui, RobotCommandHost robot)
    {
        _settings = settings;
        _robot = robot;
        var url = $"{settings.ServerUrl.TrimEnd('/')}/hubs/agent?key={Uri.EscapeDataString(settings.Key)}&agent={Uri.EscapeDataString(settings.AgentId)}";
        _hub = new HubConnectionBuilder()
            .WithUrl(url)
            .WithAutomaticReconnect(new ForeverRetry())
            .Build();
        _hub.ServerTimeout = TimeSpan.FromMinutes(2);

        _hub.On<AgentPickRequest, AgentReading>("PickAndRead", ui.PickAndReadAsync);
        _hub.On<AgentSaveRequest, string?>("Save", request => Task.FromResult(ui.Save(request)));
        _hub.On<AgentViewRequest>("View", ui.View);
        _hub.On<string>("Delete", ui.Delete);
        // The e-Sevai robot: one step per call, run here with this PC's Edge (docs/shop-agent.md).
        _hub.On<RobotCommand, RobotReply>("Robot", command => _robot.ExecuteAsync(command, _stop.Token));
        _hub.On<string, AgentInfo>("SetFolder", async folder =>
        {
            var info = ui.SetFolder(folder);
            await Task.CompletedTask;
            return info;
        });

        _hub.Reconnecting += _ => { Set("Reconnecting…"); return Task.CompletedTask; };
        _hub.Reconnected += async _ => { await HelloAsync(); Set("Connected"); };
        _hub.Closed += async _ => { Set("Disconnected"); await StartAsync(); };
    }

    public AgentInfo Info => new(Environment.MachineName, _settings.Folder, LocalStore.IsWritable(_settings.Folder), Version, _robot.HasBrowser, true);

    /// Connects, retrying every 10 seconds until the server answers (or the agent exits).
    public async Task StartAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Set("Connecting…");
                await _hub.StartAsync(_stop.Token);
                await HelloAsync();
                Set("Connected");
                return;
            }
            catch (Exception e) when (!_stop.IsCancellationRequested)
            {
                Set($"Not connected: {Short(e)}. Retrying…");
                try { await Task.Delay(TimeSpan.FromSeconds(10), _stop.Token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    public async Task HelloAsync()
    {
        if (_hub.State != HubConnectionState.Connected) return;
        // The server answers with the id and name it knows this agent by (a per-PC key has its own id).
        var identity = await _hub.InvokeAsync<AgentIdentity?>("Hello", Info);
        if (identity is null) return;
        if (_settings.AgentId != identity.Id.ToString() || _settings.Label != identity.Label)
        {
            _settings.AgentId = identity.Id.ToString();
            _settings.Label = identity.Label;
            _settings.Save();
        }
    }

    /// Read again from the viewer: the server stores the new details.
    public Task<string?> SendRereadAsync(Guid applicationId, Guid jobDocumentId, AgentReading reading) =>
        _hub.InvokeAsync<string?>("Reread", applicationId, jobDocumentId, reading);

    private void Set(string state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    private static string Short(Exception e) =>
        e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
            ? "the agent key was refused"
            : e.GetBaseException().Message.Split('\n')[0];

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _hub.DisposeAsync();
    }

    private sealed class ForeverRetry : IRetryPolicy
    {
        public TimeSpan? NextRetryDelay(RetryContext context) =>
            TimeSpan.FromSeconds(Math.Min(30, 2 + context.PreviousRetryCount * 3));
    }
}

/// What the connection needs from the tray program (dialogs and windows run on its UI thread).
public interface IAgentUi
{
    Task<AgentReading> PickAndReadAsync(AgentPickRequest request);
    string? Save(AgentSaveRequest request);
    void View(AgentViewRequest request);
    void Delete(string path);
    AgentInfo SetFolder(string folder);
}
