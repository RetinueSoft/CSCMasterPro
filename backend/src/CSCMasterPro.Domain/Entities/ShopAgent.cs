namespace CSCMasterPro.Domain.Entities;

/// One Shop Agent (one shop PC) with its own key. Created in Config > Storage, revoked on its own.
/// ShopKey: the shop it belongs to ("main" until the app has several shops): an operator only uses the
/// agents of their shop.
public class ShopAgent
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string KeyHash { get; set; } = "";          // SHA-256 of the key; the key itself is shown once
    public string ShopKey { get; set; } = "main";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public string? LastMachine { get; set; }
    public string? LastFolder { get; set; }
    public string? LastVersion { get; set; }
}
