using CSCMasterPro.Domain.Entities;

namespace CSCMasterPro.Infrastructure.Security;

public static class AuditActions
{
    public const string AadhaarRevealed = "aadhaar.revealed";
    public const string DocumentViewed = "document.viewed";
    public const string DocumentDeleted = "document.deleted";
    public const string DocumentExpired = "document.expired";
    public const string PortalAccountSaved = "settings.portal_account.saved";
    public const string PortalPasswordChanged = "settings.portal_account.password_changed";
    public const string PortalAccountDeleted = "settings.portal_account.deleted";
    public const string PortalPasswordUsed = "settings.portal_account.password_used";
    public const string PaymentAccountSaved = "settings.payment_account.saved";
    public const string PaymentAccountDeleted = "settings.payment_account.deleted";
    public const string NetBankingUserIdUsed = "settings.payment_account.login_used";
    public const string ServiceActivated = "settings.service.activated";
    public const string ServiceDeactivated = "settings.service.deactivated";
    public const string ServiceContentSaved = "settings.service.content_saved";
    public const string ServiceSetupImported = "settings.service.setup_imported";
    public const string ApplicationDocumentViewed = "application.document.viewed";
    public const string AadhaarUsedForCanSearch = "aadhaar.used_for_can_search";
    public const string AadhaarTypedOnUpload = "aadhaar.typed_on_upload";
}

public static class AuditLogExtensions
{
    /// Adds an audit row to the context; it is saved with the caller's SaveChanges.
    public static void Audit(this CscDbContext db, Guid userId, string action,
        Guid? customerId = null, Guid? documentId = null, string? note = null) =>
        db.AuditEntries.Add(new AuditEntry
        {
            Id = Guid.NewGuid(), UserId = userId, Action = action,
            CustomerId = customerId, DocumentId = documentId, Note = note,
            At = DateTimeOffset.UtcNow,
        });
}
