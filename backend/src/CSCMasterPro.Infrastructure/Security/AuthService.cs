using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure.Security;

public class AuthService(CscDbContext db, JwtTokenGenerator tokenGenerator)
{
    public async Task<OperationResult<LoginResponse>> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Phone == request.Phone, ct);
        if (user is null || !PasswordHasher.Verify(request.Password, user.PasswordHash))
            return OperationResult<LoginResponse>.Invalid("Invalid phone number or password.");
        if (!user.IsActive)
            return OperationResult<LoginResponse>.Forbidden("This account has been deactivated.");

        return OperationResult<LoginResponse>.Success(new LoginResponse(
            tokenGenerator.GenerateToken(user),
            new UserDto(user.Id, user.Name, user.Phone, user.Role)));
    }
}
