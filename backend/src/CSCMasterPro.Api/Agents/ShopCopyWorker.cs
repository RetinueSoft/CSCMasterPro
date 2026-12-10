using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;

namespace CSCMasterPro.Api.Agents;

/// Every half minute: application pictures that no shop PC has yet are sent to a connected agent, so
/// the shop's folder holds every upload even when it was made while no agent was connected.
public class ShopCopyWorker(IServiceScopeFactory scopes, AgentConnections connections, ILogger<ShopCopyWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // The same PC each time while it is online: its folder gathers them.
                var entry = connections.All(CurrentAgent.MainShop)
                    .Where(e => e.Info.FolderWritable).OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (entry is null) continue;
                using var scope = scopes.CreateScope();
                var current = scope.ServiceProvider.GetRequiredService<CurrentAgent>();
                current.Id = entry.Id;
                var sent = await scope.ServiceProvider.GetRequiredService<ApplicationService>()
                    .SendToShopPcAsync(scope.ServiceProvider.GetRequiredService<IShopAgent>(), stoppingToken);
                if (sent > 0) logger.LogInformation("{Count} upload(s) copied to the shop PC {Label}.", sent, entry.Label);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Copying uploads to the shop PC failed.");
            }
        }
    }
}
