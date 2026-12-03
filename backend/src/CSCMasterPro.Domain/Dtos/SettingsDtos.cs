using CSCMasterPro.Domain.Entities;

namespace CSCMasterPro.Domain.Dtos;

/// Never carries the password: only whether one is saved.
public record PortalAccountDto(
    Guid Id, string PortalKey, string Label, string LoginUrl, string UserName,
    bool HasPassword, string? Notes, bool IsActive, DateTimeOffset UpdatedAt);

/// Password: null or empty keeps the saved one; a value replaces it.
public record PortalAccountSaveRequest(
    string PortalKey, string Label, string LoginUrl, string UserName,
    string? Password, string? Notes, bool IsActive);

public record PaymentAccountDto(
    Guid Id, string Label, PaymentMethod Method, string? BankName, string? AccountHolder,
    string? AccountNumberMasked, string? Ifsc, string? NetBankingUserIdMasked, string? UpiId, string? WalletPortalKey,
    bool IsDefault, bool IsActive, string? Notes, DateTimeOffset UpdatedAt);

/// AccountNumber and NetBankingUserId: null or empty keeps the saved one; a value replaces it.
public record PaymentAccountSaveRequest(
    string Label, PaymentMethod Method, string? BankName, string? AccountHolder,
    string? AccountNumber, string? Ifsc, string? UpiId, string? WalletPortalKey,
    bool IsDefault, bool IsActive, string? Notes, string? NetBankingUserId = null);

/// For the portal robot only (never returned over HTTP).
public record PortalCredentials(string LoginUrl, string UserName, string Password);

/// For the payment robot only (never returned over HTTP): what it types on the bank's
/// login page. The password and OTP are typed by the operator.
public record NetBankingLogin(string BankName, string UserId);
