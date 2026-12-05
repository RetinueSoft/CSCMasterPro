using System.Security.Cryptography;
using System.Text;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Agents;

/// The key the Shop Agent connects with. An admin creates it on Config > Storage and types
/// it into the agent once; only its SHA-256 is kept. Creating a new key disconnects agents
/// using the old one at their next connect.
public class AgentKeys(CscDbContext db)
{
    public const string SettingKey = "agent.key_hash";

    public async Task<string> CreateAsync(Guid userId, CancellationToken ct)
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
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

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
