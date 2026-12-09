namespace CSCMasterPro.Infrastructure.Agents;

/// Which Shop Agent this request is for: the one on the operator's own PC, named by the web app (header
/// X-Agent-Id, learned from http://127.0.0.1:47821/whoami on that PC). Never "any online agent".
/// ShopKey: the operator's shop; only that shop's agents can be addressed (one shop, "main", until shops exist).
public class CurrentAgent
{
    public const string MainShop = "main";
    public Guid? Id { get; set; }
    public string ShopKey { get; set; } = MainShop;
}
