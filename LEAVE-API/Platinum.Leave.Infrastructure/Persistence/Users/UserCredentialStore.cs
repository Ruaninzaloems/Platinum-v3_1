using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Authentication;

namespace Platinum.Leave.Infrastructure.Persistence.Users;

internal sealed class UserCredentialStore(PlatinumLeaveDbContext dbContext) : IUserCredentialStore
{
    // Equality is evaluated by the database, so matching follows its collation exactly like EMS's
    // User_ValidateUser_sp (WHERE UserName = @Username); UserName has a unique index.
    public Task<UserCredential?> FindByUserNameAsync(string userName, CancellationToken cancellationToken) =>
        dbContext.Set<UserDetail>()
            .AsNoTracking()
            .Where(user => user.UserName == userName)
            .Select(user => new UserCredential(user.UserId, user.UserName, user.FirstName, user.LastName, user.Password))
            .FirstOrDefaultAsync(cancellationToken);
}
