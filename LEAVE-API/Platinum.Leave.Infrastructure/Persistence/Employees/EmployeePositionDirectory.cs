using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.Workspace;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

/// <summary>dbo.Payroll_Employee.PositionID, read in bulk (no writes).</summary>
internal sealed class EmployeePositionDirectory(PlatinumLeaveDbContext dbContext) : IEmployeePositionDirectory
{
    public async Task<IReadOnlyList<(int EmployeeId, int PositionId)>> GetEmployeesInPositionsAsync(IReadOnlyCollection<int> positionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(positionIds);
        if (positionIds.Count == 0)
        {
            return [];
        }

        var rows = await dbContext.Set<EmployeeRow>().AsNoTracking()
            .Where(e => e.PositionId != null && positionIds.Contains(e.PositionId.Value))
            .Select(e => new { e.Id, PositionId = e.PositionId!.Value })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => (r.Id, r.PositionId))];
    }

    public async Task<IReadOnlyDictionary<int, int>> GetPositionsOfAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        if (employeeIds.Count == 0)
        {
            return new Dictionary<int, int>();
        }

        return await dbContext.Set<EmployeeRow>().AsNoTracking()
            .Where(e => employeeIds.Contains(e.Id) && e.PositionId != null && e.PositionId > 0)
            .ToDictionaryAsync(e => e.Id, e => e.PositionId!.Value, cancellationToken);
    }
}
