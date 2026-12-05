using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Agents;

/// The Shop Agent as the server sees it (implemented over the agent's SignalR connection).
public interface IShopAgent
{
    AgentStatus Status { get; }

    /// Opens the file dialog on the shop PC and waits for the operator (up to the token's timeout).
    Task<AgentReading> PickAndReadAsync(AgentPickRequest request, CancellationToken ct);

    /// Opens the image in the agent's viewer window and returns at once.
    Task ViewAsync(AgentViewRequest request, CancellationToken ct);

    Task DeleteAsync(string path, CancellationToken ct);

    Task<AgentInfo> SetFolderAsync(string folder, CancellationToken ct);
}
