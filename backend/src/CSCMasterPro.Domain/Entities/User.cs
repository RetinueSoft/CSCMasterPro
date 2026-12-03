namespace CSCMasterPro.Domain.Entities;

/// A shop login (owner or operator).
public class User
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public enum UserRole { Admin, Operator }

/// Who did what to sensitive data (revealing an Aadhaar number, opening or deleting
/// an ID image).
public class AuditEntry
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Action { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public Guid? DocumentId { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset At { get; set; }
}
