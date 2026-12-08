using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Security;

/// What a new database needs before the first login: the reference data the app seeds
/// (service questions/documents, service settings) and one admin login. Runs at every
/// start (it only fills in what is missing) and from the `create-admin` command on a
/// server (docs/deploy-vps.md). The admin's password never comes from the repository:
/// it is typed during setup or given once as SeedAdmin__Password.
public class FirstStartService(CscDbContext db, ServiceContentService content)
{
    /// The shop owner's login on a new database (SeedAdmin:Phone overrides it).
    public const string DefaultAdminPhone = "9943135008";
    public const int MinPasswordLength = 8;

    /// Fills in the reference data the app needs. The service list, portals and field
    /// catalogue are in code (ServiceCatalog, PortalCatalog); their editable content is
    /// copied into the tables once per service, so later edits are never overwritten.
    public Task<int> SeedReferenceDataAsync(CancellationToken ct) => content.SeedAsync(ct);

    public Task<bool> HasUsersAsync(CancellationToken ct) => db.Users.AnyAsync(ct);

    /// Creates the first admin login. Only on a database with no logins at all: an existing
    /// login is never changed here.
    public async Task<OperationResult<UserDto>> CreateFirstAdminAsync(string phone, string password, CancellationToken ct)
    {
        phone = phone.Trim();
        var errors = new Dictionary<string, string>();
        if (phone.Length != 10 || !phone.All(char.IsAsciiDigit) || phone[0] < '6')
            errors["phone"] = "Enter a 10-digit mobile number.";
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
            errors["password"] = $"Use at least {MinPasswordLength} characters.";
        if (errors.Count > 0) return OperationResult<UserDto>.Invalid(errors);

        if (await db.Users.AnyAsync(ct))
            return OperationResult<UserDto>.Conflict("This database already has logins; the admin was not created again.");

        var user = new User
        {
            Id = Guid.NewGuid(),
            Name = "Admin",
            Phone = phone,
            PasswordHash = PasswordHasher.Hash(password),
            Role = UserRole.Admin,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return OperationResult<UserDto>.Success(new UserDto(user.Id, user.Name, user.Phone, user.Role));
    }

    /// A forgotten or mistyped password, set again from the server's console (set-password):
    /// only someone with access to the server can run it. Audited.
    public async Task<OperationResult<UserDto>> SetPasswordAsync(string phone, string password, CancellationToken ct)
    {
        phone = phone.Trim();
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
            return OperationResult<UserDto>.Invalid(new Dictionary<string, string> { ["password"] = $"Use at least {MinPasswordLength} characters." });
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == phone, ct);
        if (user is null) return OperationResult<UserDto>.NotFound($"No login with the phone number {phone}.");
        user.PasswordHash = PasswordHasher.Hash(password);
        user.IsActive = true;
        db.Audit(user.Id, "user.password_set_on_server", note: $"login {phone}");
        await db.SaveChangesAsync(ct);
        return OperationResult<UserDto>.Success(new UserDto(user.Id, user.Name, user.Phone, user.Role));
    }
}
