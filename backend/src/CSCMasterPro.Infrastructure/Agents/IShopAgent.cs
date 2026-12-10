using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Agents;

/// The Shop Agent as the server sees it (implemented over the agent's SignalR connection).
public interface IShopAgent
{
    /// The agent on the operator's own PC (the one the web app named); offline when none was named.
    AgentStatus Status { get; }

    /// The agent that owns a file (it keeps the image): view and delete go to that one only.
    IShopAgent ForAgent(Guid agentId);

    /// Opens the file dialog on the shop PC and waits for the operator (up to the token's timeout).
    Task<AgentReading> PickAndReadAsync(AgentPickRequest request, CancellationToken ct);

    /// Keeps a picture in the agent's folder; its path there.
    Task<string?> SaveAsync(AgentSaveRequest request, CancellationToken ct);

    /// Opens the image in the agent's viewer window and returns at once.
    Task ViewAsync(AgentViewRequest request, CancellationToken ct);

    Task DeleteAsync(string path, CancellationToken ct);

    Task<AgentInfo> SetFolderAsync(string folder, CancellationToken ct);
}
