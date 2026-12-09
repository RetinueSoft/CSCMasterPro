using System.Security.Cryptography;
using System.Text;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Agents;

/// How an agent proved itself: its id (a per-PC key's own id; for the old shared key the id the agent
/// sent, or Guid.Empty for an agent that sent none), its name and shop.
public record ResolvedAgent(Guid Id, string Label, string ShopKey, bool Legacy);

/// The key the Shop Agent connects with. An admin creates it on Config > Storage and types
/// it into the agent once; only its SHA-256 is kept. Creating a new key disconnects agents
/// using the old one at their next connect.
public class AgentKeys(CscDbContext db)
{
    public const string SettingKey = "agent.key_hash";

    public async Task<string> CreateAsync(Guid userId, CancellationToken ct)
    {
        var key = NewKey();
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.AppSettings.Add(row = new AppSetting { Key = SettingKey });
        row.Value = Hash(key);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedBy = userId;
        db.Audit(userId, "settings.agent.key_created");
        await db.SaveChangesAsync(ct);
        return key;
    }

    public async Task<bool> IsValidAsync(string? key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var stored = await db.AppSettings.AsNoTracking().Where(s => s.Key == SettingKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return stored is not null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(stored), Encoding.ASCII.GetBytes(Hash(key.Trim())));
    }

    /// A key of its own for one shop PC ("Counter 1"). Revoke it alone; other PCs keep working.
    public async Task<AgentCreated> CreateAgentAsync(string name, Guid userId, CancellationToken ct, string shopKey = "main")
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > 80) throw new ArgumentException("Give the PC a short name.", nameof(name));
        var key = NewKey();
        var agent = new ShopAgent { Id = Guid.NewGuid(), Name = name, KeyHash = Hash(key), ShopKey = shopKey, CreatedAt = DateTimeOffset.UtcNow, CreatedBy = userId };
        db.ShopAgents.Add(agent);
        db.Audit(userId, "settings.agent.created", note: name);
        await db.SaveChangesAsync(ct);
        return new AgentCreated(agent.Id, name, key);
    }

    /// Who is connecting with this key: a per-PC key (not revoked), else the old shared key (a legacy agent).
    /// clientId: the id the agent keeps in agent.json; only the old shared key uses it (a per-PC key has its own).
    public async Task<ResolvedAgent?> ResolveAsync(string? key, Guid? clientId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var hash = Hash(key.Trim());
        var own = await db.ShopAgents.FirstOrDefaultAsync(a => a.KeyHash == hash && a.RevokedAt == null, ct);
        if (own is not null) return new ResolvedAgent(own.Id, own.Name, own.ShopKey, false);
        return await IsValidAsync(key, ct) ? new ResolvedAgent(clientId ?? Guid.Empty, "", "main", true) : null;
    }

    public Task<List<ShopAgent>> ListAsync(string shopKey, CancellationToken ct) =>
        db.ShopAgents.AsNoTracking().Where(a => a.ShopKey == shopKey).OrderBy(a => a.CreatedAt).ToListAsync(ct);

    public async Task<OperationResult> RenameAsync(Guid id, string name, Guid userId, CancellationToken ct)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > 80) return OperationResult.Invalid("Give the PC a short name.");
        var agent = await db.ShopAgents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return OperationResult.NotFound("Agent not found.");
        agent.Name = name;
        db.Audit(userId, "settings.agent.renamed", note: name);
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    /// The agent's key stops working at once (a connected agent is dropped by the server, see AgentConnections.Revoke).
    public async Task<OperationResult> RevokeAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var agent = await db.ShopAgents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return OperationResult.NotFound("Agent not found.");
        agent.RevokedAt ??= DateTimeOffset.UtcNow;
        db.Audit(userId, "settings.agent.revoked", note: agent.Name);
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    /// Removes a revoked PC's key record for good (only after Revoke; the PC's stored images stay where they are).
    public async Task<OperationResult> DeleteAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var agent = await db.ShopAgents.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return OperationResult.NotFound("Agent not found.");
        if (agent.RevokedAt is null) return OperationResult.Invalid("Revoke the key first, then delete it.");
        db.ShopAgents.Remove(agent);
        db.Audit(userId, "settings.agent.deleted", note: agent.Name);
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    /// Remembers what the agent last reported (shown in Config > Storage while it is offline).
    public async Task TouchAsync(Guid id, AgentInfo info, CancellationToken ct)
    {
        var agent = await db.ShopAgents.FirstOrDefaultAsync(a => a.Id == id && a.RevokedAt == null, ct);
        if (agent is null) return;
        agent.LastSeenAt = DateTimeOffset.UtcNow;
        agent.LastMachine = info.MachineName;
        agent.LastFolder = info.Folder;
        agent.LastVersion = info.Version;
        await db.SaveChangesAsync(ct);
    }

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
