namespace CSCMasterPro.Domain.Entities;

/// The shop's login on a government portal (e.g. TN e-Sevai operator login). The
/// password is encrypted on the shop PC and never sent back to any screen; only the
/// portal robot reads it, and each read is audited.
public class PortalAccount
{
    public Guid Id { get; set; }
    public string PortalKey { get; set; } = "";          // see PortalCatalog
    public string Label { get; set; } = "";              // e.g. "e-Sevai - main operator"
    public string LoginUrl { get; set; } = "";
    public string UserName { get; set; } = "";
    public byte[]? PasswordEncrypted { get; set; }
    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

/// How government fees are paid (bank account, UPI, portal wallet). The account
/// number and the net banking login user ID are encrypted and shown masked; the
/// payment robot types the user ID on the bank's login page. Card numbers, CVV, bank
/// login passwords and OTPs are deliberately not stored: the operator completes the
/// bank's own step.
public class PaymentAccount
{
    public Guid Id { get; set; }
    public string Label { get; set; } = "";              // e.g. "SBI current a/c"
    public PaymentMethod Method { get; set; }
    public string? BankName { get; set; }
    public string? AccountHolder { get; set; }
    public byte[]? AccountNumberEncrypted { get; set; }
    public string? AccountNumberMasked { get; set; }
    public string? Ifsc { get; set; }
    public byte[]? NetBankingUserIdEncrypted { get; set; }
    public string? NetBankingUserIdMasked { get; set; }
    public string? UpiId { get; set; }
    public string? WalletPortalKey { get; set; }         // for Method = PortalWallet
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

public enum PaymentMethod { NetBanking, Upi, PortalWallet, Cash }

/// Whether the shop offers a service now. A service with no row is inactive: every
/// service starts switched off and the admin (later: super admin) turns it on. Only
/// active services show on the dashboard.
public class ServiceSetting
{
    public string ServiceKey { get; set; } = "";
    public bool IsActive { get; set; }

    /// The shop has checked the questions and documents against the live portal form.
    public bool IsVerified { get; set; }

    /// The starting (draft) questions and documents were copied in once; after that the
    /// tables are the only source, even if the admin deletes everything.
    public bool ContentSeeded { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

/// Shop-wide settings (key / value), e.g. "aadhaar.show_full".
public class AppSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}
