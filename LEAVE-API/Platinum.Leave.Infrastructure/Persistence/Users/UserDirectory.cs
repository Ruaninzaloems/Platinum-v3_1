using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Abstractions;

namespace Platinum.Leave.Infrastructure.Persistence.Users;

internal sealed class UserDirectory(PlatinumLeaveDbContext dbContext) : IUserDirectory
{
    public async Task<IReadOnlyDictionary<int, string>> GetDisplayNamesAsync(
        IEnumerable<int> userIds,
        CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var users = await dbContext.Set<UserDetail>()
            .AsNoTracking()
            .Where(user => ids.Contains(user.UserId))
            .Select(user => new { user.UserId, user.FirstName, user.LastName })
            .ToListAsync(cancellationToken);

        return users.ToDictionary(user => user.UserId, user => $"{user.FirstName} {user.LastName}".Trim());
    }
}

internal sealed class UserEmployeeLink(PlatinumLeaveDbContext dbContext) : Application.LeaveRequests.IUserEmployeeLink
{
    public async Task<int?> GetEmployeeIdAsync(int userId, CancellationToken cancellationToken)
    {
        var employeeId = await dbContext.Set<UserDetail>()
            .AsNoTracking()
            .Where(user => user.UserId == userId)
            .Select(user => user.EmployeeId)
            .FirstOrDefaultAsync(cancellationToken);
        return employeeId is > 0 ? employeeId : null;
    }
}
