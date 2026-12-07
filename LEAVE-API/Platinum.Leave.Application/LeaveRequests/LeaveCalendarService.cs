using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Application.LeaveDays;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Application.LeaveRequests;

/// <summary>The shift scheduled on a date (Const_Shift), for display.</summary>
public sealed record CalendarShift(int ShiftId, string Name, string? ShortName, TimeOnly? StartTime, TimeOnly? EndTime, decimal Hours, bool IsWorkingDay);

/// <summary>One date: the scheduled shift, the public holiday and the leave on it.</summary>
public sealed record CalendarDay(DateOnly Date, CalendarShift? Shift, string? PublicHoliday, IReadOnlyList<CalendarLeaveDay> Leave);

/// <param name="ScheduleError">Why no shifts can be shown (e.g. no shift rotation); the leave and holidays still are.</param>
public sealed record EmployeeCalendar(int EmployeeId, DateOnly From, DateOnly To, string? ScheduleError, IReadOnlyList<CalendarDay> Days);

/// <summary>
/// An employee's calendar: shifts worked out on demand from the current rotation (nothing stored per day), public
/// holidays from the V2 resolver and the leave of their requests. Self-Service shows every active status (draft, awaiting
/// approval, approved, cancellation requested); the module calendar will ask for approved leave only.
/// </summary>
public sealed class LeaveCalendarService(
    IWorkScheduleReader schedules,
    PublicHolidayCalendar publicHolidays,
    ILeaveRequestRepository requests)
{
    /// <summary>A year view with whole weeks around it fits.</summary>
    public const int MaxRangeDays = 380;

    public async Task<OperationResult<EmployeeCalendar>> GetAsync(
        int employeeId,
        DateOnly from,
        DateOnly to,
        IReadOnlyCollection<LeaveRequestStatus>? statuses,
        CancellationToken cancellationToken)
    {
        if (to < from)
        {
            return OperationResult.Invalid<EmployeeCalendar>("To", "The end date cannot be before the start date.");
        }

        if (to.DayNumber - from.DayNumber + 1 > MaxRangeDays)
        {
            return OperationResult.Invalid<EmployeeCalendar>("To", $"A calendar can show at most {MaxRangeDays} days.");
        }

        var data = await schedules.LoadAsync(employeeId, cancellationToken);
        if (data is null)
        {
            return OperationResult.NotFound<EmployeeCalendar>($"Employee {employeeId} was not found.");
        }

        var schedule = WorkScheduleResolver.Resolve(data.Employee, data.Rotation, data.Shifts, from, to);
        var shiftByDate = schedule.Days.ToDictionary(day => day.Date);
        var holidayByDate = (await publicHolidays.GetHolidaysAsync(from, to, cancellationToken)).ToDictionary(holiday => holiday.Date);
        var leaveByDate = (await requests.GetLeaveDaysAsync([employeeId], from, to, statuses, cancellationToken))
            .ToLookup(day => day.Date);

        var days = new List<CalendarDay>(to.DayNumber - from.DayNumber + 1);
        for (var date = from; ; date = date.AddDays(1))
        {
            CalendarShift? shift = null;
            if (shiftByDate.TryGetValue(date, out var scheduled))
            {
                var definition = data.Shifts.GetValueOrDefault(scheduled.ShiftId);
                shift = new CalendarShift(
                    scheduled.ShiftId,
                    scheduled.ShiftName,
                    string.IsNullOrWhiteSpace(definition?.ShortName) ? null : definition.ShortName.Trim(),
                    scheduled.IsWorkingDay ? definition?.StartTime : null,
                    scheduled.IsWorkingDay ? definition?.EndTime : null,
                    scheduled.ScheduledHours,
                    scheduled.IsWorkingDay);
            }

            days.Add(new CalendarDay(
                date,
                shift,
                holidayByDate.GetValueOrDefault(date)?.Sources[0].Description,
                [.. leaveByDate[date]]));

            if (date == to)
            {
                break;
            }
        }

        return OperationResult.Succeeded(new EmployeeCalendar(employeeId, from, to, schedule.Error?.Message, days));
    }
}
