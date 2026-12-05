using System.Reflection;
using CSCMasterPro.Domain.Dtos;
using Microsoft.AspNetCore.SignalR.Client;

namespace CSCMasterPro.Agent;

/// The agent's one outgoing connection to the server (SignalR over HTTPS / WebSocket).
/// The server calls PickAndRead, View, Delete and SetFolder over it; nothing listens on this PC.
public sealed class AgentConnection : IAsyncDisposable
{
    private readonly AgentSettings _settings;
    private readonly HubConnection _hub;
    private readonly CancellationTokenSource _stop = new();

    public event Action<string>? StateChanged;
    public string State { get; private set; } = "Starting…";

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    public AgentConnection(AgentSettings settings, IAgentUi ui)
    {
        _settings = settings;
        var url = $"{settings.ServerUrl.TrimEnd('/')}/hubs/agent?key={Uri.EscapeDataString(settings.Key)}";
        _hub = new HubConnectionBuilder()
            .WithUrl(url)
            .WithAutomaticReconnect(new ForeverRetry())
            .Build();
        _hub.ServerTimeout = TimeSpan.FromMinutes(2);

        _hub.On<AgentPickRequest, AgentReading>("PickAndRead", ui.PickAndReadAsync);
        _hub.On<AgentViewRequest>("View", ui.View);
        _hub.On<string>("Delete", ui.Delete);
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

    public AgentInfo Info => new(Environment.MachineName, _settings.Folder, LocalStore.IsWritable(_settings.Folder), Version);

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

    public Task HelloAsync() => _hub.State == HubConnectionState.Connected ? _hub.InvokeAsync("Hello", Info) : Task.CompletedTask;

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
    void View(AgentViewRequest request);
    void Delete(string path);
    AgentInfo SetFolder(string folder);
}
