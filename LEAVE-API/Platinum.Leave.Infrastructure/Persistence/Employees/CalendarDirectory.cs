using Microsoft.EntityFrameworkCore;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Infrastructure.Persistence.Lookups;

namespace Platinum.Leave.Infrastructure.Persistence.Employees;

/// <summary>Employees with their current position's Department and Division, and the calendar's filter lists.</summary>
internal sealed class CalendarDirectory(PlatinumLeaveDbContext dbContext) : ICalendarDirectory
{
    public async Task<CalendarFilters> GetFiltersAsync(CancellationToken cancellationToken)
    {
        var departments = await dbContext.Set<DepartmentRow>()
            .AsNoTracking()
            .OrderBy(row => row.Name)
            .Select(row => new OrganisationUnit(row.Id, row.Name, row.Code, null, row.Enabled))
            .ToListAsync(cancellationToken);
        var divisions = await dbContext.Set<DivisionRow>()
            .AsNoTracking()
            .OrderBy(row => row.Name)
            .Select(row => new OrganisationUnit(row.Id, row.Name, row.Code, row.DepartmentId, row.Enabled))
            .ToListAsync(cancellationToken);
        var leaveTypes = await (
                from type in dbContext.Set<LeaveType>().AsNoTracking()
                join classification in dbContext.Set<LeaveClassificationRow>() on type.LeaveClassificationId equals classification.Id into classifications
                from classification in classifications.DefaultIfEmpty()
                orderby type.Description
                select new CalendarLeaveTypeOption(type.Id, type.Description, classification == null ? null : classification.Color))
            .ToListAsync(cancellationToken);

        return new CalendarFilters(
            [.. departments.Select(Trimmed)],
            [.. divisions.Select(Trimmed)],
            [.. leaveTypes.Select(type => type with { Color = string.IsNullOrWhiteSpace(type.Color) ? null : type.Color.Trim() })]);
    }

    public async Task<IReadOnlyList<RosterEmployeeFacts>> GetEmployeesAsync(
        DateOnly firstDate,
        DateOnly lastDate,
        int? departmentId,
        int? divisionId,
        string? search,
        CancellationToken cancellationToken)
    {
        var start = firstDate.ToDateTime(TimeOnly.MinValue);
        var end = lastDate.ToDateTime(TimeOnly.MinValue);
        var query =
            from employee in dbContext.Set<EmployeeRow>().AsNoTracking()
            join position in dbContext.Set<PositionRow>() on employee.PositionId equals position.Id into positions
            from position in positions.DefaultIfEmpty()
            join department in dbContext.Set<DepartmentRow>() on position.DepartmentId equals department.Id into departments
            from department in departments.DefaultIfEmpty()
            join division in dbContext.Set<DivisionRow>() on position.DivisionId equals division.Id into divisions
            from division in divisions.DefaultIfEmpty()
            where (employee.JoiningDate == null || employee.JoiningDate <= end) && (employee.EndDate == null || employee.EndDate >= start)
            select new
            {
                employee.Id,
                employee.EmpCode,
                employee.FirstName,
                employee.Surname,
                DepartmentId = (int?)position.DepartmentId,
                Department = department.Name,
                DivisionId = position.DivisionId,
                Division = division.Name,
            };

        if (departmentId is int dept)
        {
            query = query.Where(row => row.DepartmentId == dept);
        }

        if (divisionId is int div)
        {
            query = query.Where(row => row.DivisionId == div);
        }

        var rows = await query.ToListAsync(cancellationToken);
        var text = search?.Trim();
        return [.. rows
            .Select(row => new RosterEmployeeFacts(
                row.Id,
                string.IsNullOrWhiteSpace(row.EmpCode) ? null : row.EmpCode.Trim(),
                $"{row.Surname.Trim()}, {row.FirstName.Trim()}",
                row.DepartmentId,
                row.Department?.Trim(),
                row.DivisionId,
                row.Division?.Trim()))
            .Where(e => string.IsNullOrEmpty(text)
                || e.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (e.EmpCode?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false)
                || e.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == text)
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static OrganisationUnit Trimmed(OrganisationUnit unit) =>
        unit with { Name = unit.Name.Trim(), Code = string.IsNullOrWhiteSpace(unit.Code) ? null : unit.Code.Trim() };
}
