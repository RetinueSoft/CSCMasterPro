using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Security;

/// How Aadhaar numbers are shown. The shop (a TN-approved e-Sevai agent) chose to show the
/// full 12 digits to its staff by default ("aadhaar.show_full", Config > Privacy); it can
/// be switched back to masked (XXXX XXXX 1234). The number is always stored encrypted.
public class AadhaarDisplay(CscDbContext db, SecureStore store)
{
    public const string SettingKey = "aadhaar.show_full";
    private bool? _showFull;

    public async Task<bool> ShowFullAsync(CancellationToken ct = default) =>
        _showFull ??= await db.AppSettings.AsNoTracking().Where(s => s.Key == SettingKey)
            .Select(s => s.Value).FirstOrDefaultAsync(ct) is not { } v || v != "false";

    public async Task SetShowFullAsync(bool show, Guid userId, CancellationToken ct)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == SettingKey, ct);
        if (row is null) db.AppSettings.Add(row = new AppSetting { Key = SettingKey });
        row.Value = show ? "true" : "false";
        row.UpdatedAt = DateTimeOffset.UtcNow;
        row.UpdatedBy = userId;
        db.Audit(userId, show ? "settings.aadhaar.show_full" : "settings.aadhaar.masked");
        await db.SaveChangesAsync(ct);
        _showFull = show;
    }

    /// The text to show: all 12 digits ("1234 5678 9012") when the setting is on and the
    /// full number is known, otherwise the masked form.
    public async Task<string?> ShowAsync(byte[]? encrypted, string? masked, CancellationToken ct = default) =>
        encrypted is not null && await ShowFullAsync(ct) ? Spaced(store.UnprotectAadhaar(encrypted)) : masked;

    public static string Spaced(string n) => $"{n[..4]} {n[4..8]} {n[8..]}";

    /// Fills the lookup code on rows that have an encrypted number but no code yet
    /// (rows saved before search by Aadhaar existed). Runs at startup.
    public async Task<int> FillLookupCodesAsync(CancellationToken ct)
    {
        var count = 0;
        foreach (var c in await db.Customers.Where(c => c.AadhaarEncrypted != null && c.AadhaarHash == null).ToListAsync(ct))
        {
            c.AadhaarHash = store.AadhaarLookupCode(store.UnprotectAadhaar(c.AadhaarEncrypted!));
            count++;
        }
        foreach (var d in await db.CustomerDocuments.Where(d => d.DocumentNumberEncrypted != null && d.AadhaarHash == null).ToListAsync(ct))
        {
            d.AadhaarHash = store.AadhaarLookupCode(store.UnprotectAadhaar(d.DocumentNumberEncrypted!));
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }
}
