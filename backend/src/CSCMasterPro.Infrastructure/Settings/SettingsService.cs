using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Settings;

/// Config page: portal logins and payment accounts. Secrets are write-only from the
/// screen's side: they are saved encrypted and never returned. Only the portal robot
/// reads a password, through <see cref="GetPortalCredentialsAsync"/>, which is audited.
public partial class SettingsService(CscDbContext db, SecureStore store)
{
    // ---------- Portal logins ----------

    public async Task<List<PortalAccountDto>> ListPortalAccountsAsync(CancellationToken ct) =>
        (await db.PortalAccounts.AsNoTracking().OrderBy(a => a.PortalKey).ThenBy(a => a.Label).ToListAsync(ct))
        .Select(ToDto).ToList();

    public async Task<OperationResult<PortalAccountDto>> SavePortalAccountAsync(
        Guid? id, PortalAccountSaveRequest r, Guid userId, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        if (!PortalCatalog.IsKnown(r.PortalKey)) errors["portalKey"] = "Pick a portal.";
        if (string.IsNullOrWhiteSpace(r.Label)) errors["label"] = "Give this login a name.";
        if (string.IsNullOrWhiteSpace(r.UserName)) errors["userName"] = "User ID is required.";
        if (!Uri.TryCreate(r.LoginUrl?.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            errors["loginUrl"] = "Enter the portal's https:// login address.";

        PortalAccount? account = null;
        if (id is not null)
        {
            account = await db.PortalAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) return OperationResult<PortalAccountDto>.NotFound("Login not found.");
        }
        var newPassword = string.IsNullOrEmpty(r.Password) ? null : r.Password;
        if (account is null && newPassword is null) errors["password"] = "Password is required.";
        if (errors.Count > 0) return OperationResult<PortalAccountDto>.Invalid(errors);

        var userName = r.UserName.Trim();
        var duplicate = await db.PortalAccounts.AnyAsync(a =>
            a.PortalKey == r.PortalKey && a.UserName == userName && a.Id != (id ?? Guid.Empty), ct);
        if (duplicate) return OperationResult<PortalAccountDto>.Conflict("This user ID is already saved for this portal.");

        if (account is null)
        {
            account = new PortalAccount { Id = Guid.NewGuid() };
            db.PortalAccounts.Add(account);
        }
        account.PortalKey = r.PortalKey;
        account.Label = r.Label.Trim();
        account.LoginUrl = url!.ToString();
        account.UserName = userName;
        account.Notes = string.IsNullOrWhiteSpace(r.Notes) ? null : r.Notes.Trim();
        account.IsActive = r.IsActive;
        account.UpdatedAt = DateTimeOffset.UtcNow;
        account.UpdatedBy = userId;
        if (newPassword is not null)
        {
            account.PasswordEncrypted = store.ProtectSecret(newPassword);
            db.Audit(userId, AuditActions.PortalPasswordChanged, note: $"{account.PortalKey} / {account.UserName}");
        }
        db.Audit(userId, AuditActions.PortalAccountSaved, note: $"{account.PortalKey} / {account.UserName}");
        await db.SaveChangesAsync(ct);
        return OperationResult<PortalAccountDto>.Success(ToDto(account));
    }

    public async Task<OperationResult> DeletePortalAccountAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var account = await db.PortalAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return OperationResult.NotFound("Login not found.");
        db.PortalAccounts.Remove(account);
        db.Audit(userId, AuditActions.PortalAccountDeleted, note: $"{account.PortalKey} / {account.UserName}");
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    /// For the portal robot: the active login for a portal, password decrypted. Every
    /// call is audited with the reason (e.g. the application it is for).
    public async Task<OperationResult<PortalCredentials>> GetPortalCredentialsAsync(
        string portalKey, Guid userId, string reason, CancellationToken ct)
    {
        var account = await db.PortalAccounts
            .Where(a => a.PortalKey == portalKey && a.IsActive && a.PasswordEncrypted != null)
            .OrderBy(a => a.Label).FirstOrDefaultAsync(ct);
        if (account is null)
            return OperationResult<PortalCredentials>.NotFound($"No active login saved for {portalKey}. Add it on the Config page.");
        db.Audit(userId, AuditActions.PortalPasswordUsed, note: $"{account.PortalKey} / {account.UserName}: {reason}");
        await db.SaveChangesAsync(ct);
        return OperationResult<PortalCredentials>.Success(
            new PortalCredentials(account.LoginUrl, account.UserName, store.UnprotectSecret(account.PasswordEncrypted!)));
    }

    private static PortalAccountDto ToDto(PortalAccount a) => new(
        a.Id, a.PortalKey, a.Label, a.LoginUrl, a.UserName, a.PasswordEncrypted is not null, a.Notes, a.IsActive, a.UpdatedAt);

    // ---------- Payment accounts ----------

    public async Task<List<PaymentAccountDto>> ListPaymentAccountsAsync(CancellationToken ct) =>
        (await db.PaymentAccounts.AsNoTracking().OrderByDescending(a => a.IsDefault).ThenBy(a => a.Label).ToListAsync(ct))
        .Select(ToDto).ToList();

    public async Task<OperationResult<PaymentAccountDto>> SavePaymentAccountAsync(
        Guid? id, PaymentAccountSaveRequest r, Guid userId, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        if (string.IsNullOrWhiteSpace(r.Label)) errors["label"] = "Give this account a name.";
        var accountNumber = r.AccountNumber?.Replace(" ", "");
        if (!string.IsNullOrEmpty(accountNumber) && !AccountNumberRegex().IsMatch(accountNumber))
            errors["accountNumber"] = "Account number is 9 to 18 digits.";
        var ifsc = r.Ifsc?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(ifsc) && !IfscRegex().IsMatch(ifsc)) errors["ifsc"] = "IFSC is 4 letters, 0, then 6 letters/digits.";
        var netBankingUserId = r.NetBankingUserId?.Trim();
        if (!string.IsNullOrEmpty(netBankingUserId) && (netBankingUserId.Length < 3 || netBankingUserId.Length > 64 || netBankingUserId.Any(char.IsWhiteSpace)))
            errors["netBankingUserId"] = "Login user ID is 3 to 64 characters without spaces.";
        var upi = r.UpiId?.Trim();
        if (!string.IsNullOrEmpty(upi) && !UpiRegex().IsMatch(upi)) errors["upiId"] = "UPI ID looks like name@bank.";

        PaymentAccount? account = null;
        if (id is not null)
        {
            account = await db.PaymentAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) return OperationResult<PaymentAccountDto>.NotFound("Payment account not found.");
        }
        var hasNumber = !string.IsNullOrEmpty(accountNumber) || account?.AccountNumberEncrypted is not null;
        switch (r.Method)
        {
            case PaymentMethod.NetBanking when !hasNumber: errors["accountNumber"] = "Account number is required for net banking."; break;
            case PaymentMethod.NetBanking when string.IsNullOrEmpty(ifsc) && string.IsNullOrEmpty(account?.Ifsc): errors["ifsc"] = "IFSC is required for net banking."; break;
            case PaymentMethod.Upi when string.IsNullOrEmpty(upi): errors["upiId"] = "UPI ID is required."; break;
            case PaymentMethod.PortalWallet when r.WalletPortalKey is null || !PortalCatalog.IsKnown(r.WalletPortalKey): errors["walletPortalKey"] = "Pick the portal of this wallet."; break;
        }
        if (errors.Count > 0) return OperationResult<PaymentAccountDto>.Invalid(errors);

        if (account is null)
        {
            account = new PaymentAccount { Id = Guid.NewGuid() };
            db.PaymentAccounts.Add(account);
        }
        account.Label = r.Label.Trim();
        account.Method = r.Method;
        account.BankName = Clean(r.BankName);
        account.AccountHolder = Clean(r.AccountHolder);
        if (!string.IsNullOrEmpty(accountNumber))
        {
            account.AccountNumberEncrypted = store.ProtectSecret(accountNumber);
            account.AccountNumberMasked = "XXXX" + accountNumber[^4..];
        }
        account.Ifsc = string.IsNullOrEmpty(ifsc) ? account.Ifsc : ifsc;
        if (!string.IsNullOrEmpty(netBankingUserId))
        {
            account.NetBankingUserIdEncrypted = store.ProtectSecret(netBankingUserId);
            account.NetBankingUserIdMasked = MaskUserId(netBankingUserId);
        }
        account.UpiId = string.IsNullOrEmpty(upi) ? null : upi;
        account.WalletPortalKey = r.Method == PaymentMethod.PortalWallet ? r.WalletPortalKey : null;
        account.IsActive = r.IsActive;
        account.Notes = Clean(r.Notes);
        account.UpdatedAt = DateTimeOffset.UtcNow;
        account.UpdatedBy = userId;

        // Only one default account.
        if (r.IsDefault)
            await db.PaymentAccounts.Where(a => a.Id != account.Id && a.IsDefault)
                .ForEachAsync(a => a.IsDefault = false, ct);
        account.IsDefault = r.IsDefault;

        db.Audit(userId, AuditActions.PaymentAccountSaved, note: $"{account.Label} ({account.Method})");
        await db.SaveChangesAsync(ct);
        return OperationResult<PaymentAccountDto>.Success(ToDto(account));
    }

    public async Task<OperationResult> DeletePaymentAccountAsync(Guid id, Guid userId, CancellationToken ct)
    {
        var account = await db.PaymentAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (account is null) return OperationResult.NotFound("Payment account not found.");
        db.PaymentAccounts.Remove(account);
        db.Audit(userId, AuditActions.PaymentAccountDeleted, note: account.Label);
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    /// For the payment robot: the bank's login user ID, decrypted. Every call is audited.
    public async Task<OperationResult<NetBankingLogin>> GetNetBankingLoginAsync(
        Guid paymentAccountId, Guid userId, string reason, CancellationToken ct)
    {
        var account = await db.PaymentAccounts.FirstOrDefaultAsync(a => a.Id == paymentAccountId && a.IsActive, ct);
        if (account?.NetBankingUserIdEncrypted is null)
            return OperationResult<NetBankingLogin>.NotFound("No net banking login user ID saved for this account. Add it on the Config page.");
        db.Audit(userId, AuditActions.NetBankingUserIdUsed, note: $"{account.Label}: {reason}");
        await db.SaveChangesAsync(ct);
        return OperationResult<NetBankingLogin>.Success(
            new NetBankingLogin(account.BankName ?? "", store.UnprotectSecret(account.NetBankingUserIdEncrypted)));
    }

    /// First 2 and last 2 characters visible: "te*****or".
    public static string MaskUserId(string id) =>
        id.Length <= 4 ? new string('*', id.Length) : $"{id[..2]}{new string('*', id.Length - 4)}{id[^2..]}";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static PaymentAccountDto ToDto(PaymentAccount a) => new(
        a.Id, a.Label, a.Method, a.BankName, a.AccountHolder, a.AccountNumberMasked, a.Ifsc, a.NetBankingUserIdMasked, a.UpiId,
        a.WalletPortalKey, a.IsDefault, a.IsActive, a.Notes, a.UpdatedAt);

    [GeneratedRegex(@"^\d{9,18}$")] private static partial Regex AccountNumberRegex();
    [GeneratedRegex(@"^[A-Z]{4}0[A-Z0-9]{6}$")] private static partial Regex IfscRegex();
    [GeneratedRegex(@"^[a-zA-Z0-9.\-_]{2,256}@[a-zA-Z]{2,64}$")] private static partial Regex UpiRegex();
}
