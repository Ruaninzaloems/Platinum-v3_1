using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Application.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Application.LeaveRequests;

/// <summary>A department, or a division (with its department).</summary>
public sealed record OrganisationUnit(int Id, string Name, string? Code, int? DepartmentId, bool Enabled);

/// <summary>A V2 Leave Type with its classification colour, for the calendar's filter and legend.</summary>
public sealed record CalendarLeaveTypeOption(int Id, string Description, string? Color);

public sealed record CalendarFilters(
    IReadOnlyList<OrganisationUnit> Departments,
    IReadOnlyList<OrganisationUnit> Divisions,
    IReadOnlyList<CalendarLeaveTypeOption> LeaveTypes);

/// <summary>An employee as the leave calendar lists them; Department and Division are those of the current position.</summary>
public sealed record RosterEmployeeFacts(
    int Id,
    string? EmpCode,
    string Name,
    int? DepartmentId,
    string? Department,
    int? DivisionId,
    string? Division);

/// <summary>Employees and organisation units for the module leave calendar (read-only EMS data).</summary>
public interface ICalendarDirectory
{
    Task<CalendarFilters> GetFiltersAsync(CancellationToken cancellationToken);

    /// <summary>Employees employed on any date of the inclusive range, optionally in one department/division or matching a search.</summary>
    Task<IReadOnlyList<RosterEmployeeFacts>> GetEmployeesAsync(
        DateOnly firstDate,
        DateOnly lastDate,
        int? departmentId,
        int? divisionId,
        string? search,
        CancellationToken cancellationToken);
}

public sealed record RosterRequest(
    DateOnly From,
    DateOnly To,
    int? DepartmentId,
    int? DivisionId,
    int? LeaveTypeId,
    string? Search,
    bool OnlyWithLeave);

/// <param name="OffDates">Dates the employee is not scheduled to work (shaded on the roster).</param>
/// <param name="ScheduleError">Why the shifts cannot be shown; the leave still is.</param>
public sealed record RosterEmployee(
    RosterEmployeeFacts Employee,
    IReadOnlyList<DateOnly> OffDates,
    IReadOnlyList<CalendarLeaveDay> Leave,
    string? ScheduleError);

public sealed record RosterHoliday(DateOnly Date, string Name);

/// <param name="BusiestDay">The date in view with the most employees on leave (null when nobody is).</param>
public sealed record RosterSummary(
    int OnLeaveToday,
    int RequestsInView,
    int EmployeesInView,
    int EmployeesOnLeaveInView,
    DateOnly? BusiestDay,
    int BusiestDayCount);

public sealed record LeaveRoster(
    DateOnly From,
    DateOnly To,
    IReadOnlyList<RosterHoliday> Holidays,
    IReadOnlyList<RosterEmployee> Employees,
    RosterSummary Summary);

/// <summary>
/// The module Leave Calendar (permission 3308): APPROVED leave of many employees (agreed 2026-10-20), with their off
/// days from the current rotation and the public holidays, for the roster and month views. Department and Division come
/// from each employee's current position.
/// </summary>
public sealed class LeaveRosterService(
    ICalendarDirectory directory,
    IWorkScheduleReader schedules,
    PublicHolidayCalendar publicHolidays,
    ILeaveRequestRepository requests,
    TimeProvider timeProvider)
{
    /// <summary>A month view in whole weeks fits (6 weeks); a little more for a wide roster.</summary>
    public const int MaxRangeDays = 62;

    private static readonly LeaveRequestStatus[] Shown = [LeaveRequestStatus.Approved];

    public Task<CalendarFilters> GetFiltersAsync(CancellationToken cancellationToken) => directory.GetFiltersAsync(cancellationToken);

    public async Task<OperationResult<LeaveRoster>> GetAsync(RosterRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.To < request.From)
        {
            return OperationResult.Invalid<LeaveRoster>("To", "The end date cannot be before the start date.");
        }

        if (request.To.DayNumber - request.From.DayNumber + 1 > MaxRangeDays)
        {
            return OperationResult.Invalid<LeaveRoster>("To", $"The leave calendar can show at most {MaxRangeDays} days.");
        }

        var employees = await directory.GetEmployeesAsync(request.From, request.To, request.DepartmentId, request.DivisionId, request.Search, cancellationToken);
        var ids = employees.Select(e => e.Id).ToList();
        var today = DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

        var leave = Filter(await requests.GetLeaveDaysAsync(ids, request.From, request.To, Shown, cancellationToken), request.LeaveTypeId);
        // "On leave today" is about today even when another month is shown.
        List<CalendarLeaveDay> leaveToday = request.From <= today && today <= request.To
            ? [.. leave.Where(day => day.Date == today)]
            : Filter(await requests.GetLeaveDaysAsync(ids, today, today, Shown, cancellationToken), request.LeaveTypeId);
        var leaveByEmployee = leave.ToLookup(day => day.EmployeeId);

        var shown = request.OnlyWithLeave ? employees.Where(e => leaveByEmployee.Contains(e.Id)).ToList() : employees;
        var scheduleData = await schedules.LoadManyAsync([.. shown.Select(e => e.Id)], cancellationToken);
        var rows = shown
            .Select(employee =>
            {
                var schedule = scheduleData.TryGetValue(employee.Id, out var data)
                    ? WorkScheduleResolver.Resolve(data.Employee, data.Rotation, data.Shifts, request.From, request.To)
                    : null;
                return new RosterEmployee(
                    employee,
                    [.. schedule?.Days.Where(day => !day.IsWorkingDay).Select(day => day.Date) ?? []],
                    [.. leaveByEmployee[employee.Id]],
                    schedule?.Error?.Message);
            })
            .ToList();

        var holidays = (await publicHolidays.GetHolidaysAsync(request.From, request.To, cancellationToken))
            .Select(holiday => new RosterHoliday(holiday.Date, holiday.Sources[0].Description))
            .ToList();

        var perDay = leave.GroupBy(day => day.Date).Select(g => (Date: g.Key, Count: g.Select(d => d.EmployeeId).Distinct().Count()))
            .OrderByDescending(d => d.Count).ThenBy(d => d.Date).FirstOrDefault();
        var summary = new RosterSummary(
            leaveToday.Select(day => day.EmployeeId).Distinct().Count(),
            leave.Select(day => day.LeaveRequestId).Distinct().Count(),
            rows.Count,
            leaveByEmployee.Count,
            perDay.Count > 0 ? perDay.Date : null,
            perDay.Count);

        return OperationResult.Succeeded(new LeaveRoster(request.From, request.To, holidays, rows, summary));
    }

    private static List<CalendarLeaveDay> Filter(IReadOnlyList<CalendarLeaveDay> days, int? leaveTypeId) =>
        leaveTypeId is int typeId ? [.. days.Where(day => day.LeaveTypeId == typeId)] : [.. days];
}
