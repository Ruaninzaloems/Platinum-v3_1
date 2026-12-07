using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.LeaveDays;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

/// <summary>Reads employees' schedule settings and the rotations and shifts they use (read-only, no tracking).</summary>
internal sealed class WorkScheduleReader(PlatinumLeaveDbContext dbContext) : IWorkScheduleReader
{
    public async Task<EmployeeScheduleData?> LoadAsync(int employeeId, CancellationToken cancellationToken) =>
        (await LoadManyAsync([employeeId], cancellationToken)).GetValueOrDefault(employeeId);

    /// <summary>Four queries whatever the number of employees: employees, their rotations, rotation weeks, shifts.</summary>
    public async Task<IReadOnlyDictionary<int, EmployeeScheduleData>> LoadManyAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        if (employeeIds.Count == 0)
        {
            return new Dictionary<int, EmployeeScheduleData>();
        }

        var ids = employeeIds.Distinct().ToList();
        var employees = await dbContext.Set<EmployeeRow>()
            .AsNoTracking()
            .Where(row => ids.Contains(row.Id))
            .Select(row => new { row.Id, row.JoiningDate, row.ShiftRotationId, row.RotationId })
            .ToListAsync(cancellationToken);

        var rotationIds = employees.Select(e => e.ShiftRotationId).OfType<int>().Distinct().ToList();
        var headers = await dbContext.Set<ShiftRotationRow>()
            .AsNoTracking()
            .Where(row => rotationIds.Contains(row.Id))
            .ToListAsync(cancellationToken);
        var weeks = (await dbContext.Set<ShiftRotationWeekRow>()
                .AsNoTracking()
                .Where(row => rotationIds.Contains(row.ShiftRotationId))
                .ToListAsync(cancellationToken))
            .ToLookup(week => week.ShiftRotationId);
        var rotations = headers.ToDictionary(
            header => header.Id,
            header => new RotationDefinition(
                header.Id,
                header.Name.Trim(),
                [.. weeks[header.Id].Select(week => new RotationWeek(week.Id, week.WeekNo, week.Enabled, week.Week))]));

        var shifts = await dbContext.Set<ShiftRow>()
            .AsNoTracking()
            .ToDictionaryAsync(
                row => row.Id,
                row => new ShiftDefinition(row.Id, row.Name, row.TotalHoursWorked, row.ShortName, row.StartTime, row.EndTime),
                cancellationToken);

        return employees.ToDictionary(
            employee => employee.Id,
            employee => new EmployeeScheduleData(
                new EmployeeScheduleFacts(
                    employee.Id,
                    employee.JoiningDate is DateTime joined ? DateOnly.FromDateTime(joined) : null,
                    employee.ShiftRotationId,
                    employee.RotationId),
                employee.ShiftRotationId is int rotationId ? rotations.GetValueOrDefault(rotationId) : null,
                shifts));
    }
}
