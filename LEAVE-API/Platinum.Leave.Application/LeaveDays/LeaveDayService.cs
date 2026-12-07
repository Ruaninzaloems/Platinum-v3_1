using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Application.LeaveDays;

/// <summary>An employee's current schedule settings and the rotation and shift definitions they refer to.</summary>
public sealed record EmployeeScheduleData(
    EmployeeScheduleFacts Employee,
    RotationDefinition? Rotation,
    IReadOnlyDictionary<int, ShiftDefinition> Shifts);

/// <summary>Reads schedule data from Payroll_Employee, Payroll_ShiftRotation(Detail) and Const_Shift; never the legacy calendar.</summary>
public interface IWorkScheduleReader
{
    /// <summary>Null when the employee does not exist.</summary>
    Task<EmployeeScheduleData?> LoadAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>Several employees at once (calendars); employees that do not exist are left out.</summary>
    Task<IReadOnlyDictionary<int, EmployeeScheduleData>> LoadManyAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);
}

/// <summary>
/// Works out an employee's schedule and the leave days a request would charge. Nothing is saved: capture stores the
/// returned day detail with the request. Schedule resolution, day charge rules and (later) deduction-priority
/// allocation are separate steps.
/// </summary>
public sealed class LeaveDayService(
    IWorkScheduleReader scheduleReader,
    ILeaveTypeRepository leaveTypes,
    PublicHolidayCalendar publicHolidays)
{
    /// <summary>Technical guard against runaway ranges; not a business rule.</summary>
    public const int MaxRangeDays = 732;

    public async Task<OperationResult<WorkScheduleResult>> GetScheduleAsync(
        int employeeId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        if (RangeErrors(from, to) is { Count: > 0 } errors)
        {
            return OperationResult.Invalid<WorkScheduleResult>(errors);
        }

        var data = await scheduleReader.LoadAsync(employeeId, cancellationToken);
        return data is null
            ? OperationResult.NotFound<WorkScheduleResult>($"Employee {employeeId} was not found.")
            : OperationResult.Succeeded(WorkScheduleResolver.Resolve(data.Employee, data.Rotation, data.Shifts, from, to));
    }

    public async Task<OperationResult<LeaveDayCalculation>> CalculateAsync(
        int employeeId,
        int leaveTypeId,
        LeaveDayRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (RangeErrors(request.From, request.To) is { Count: > 0 } errors)
        {
            return OperationResult.Invalid<LeaveDayCalculation>(errors);
        }

        var leaveType = await leaveTypes.GetAsync(leaveTypeId, cancellationToken);
        if (leaveType is null)
        {
            return OperationResult.NotFound<LeaveDayCalculation>($"Leave Type {leaveTypeId} was not found.");
        }

        var data = await scheduleReader.LoadAsync(employeeId, cancellationToken);
        if (data is null)
        {
            return OperationResult.NotFound<LeaveDayCalculation>($"Employee {employeeId} was not found.");
        }

        var schedule = WorkScheduleResolver.Resolve(data.Employee, data.Rotation, data.Shifts, request.From, request.To);
        var holidays = await publicHolidays.GetHolidaysAsync(request.From, request.To, cancellationToken);
        return OperationResult.Succeeded(LeaveDayCalculator.Calculate(LeaveDayRules.For(leaveType), request, schedule, holidays));
    }

    private static List<FieldError> RangeErrors(DateOnly from, DateOnly to)
    {
        if (to < from)
        {
            return [new FieldError("To", "The end date cannot be before the start date.")];
        }

        return to.DayNumber - from.DayNumber + 1 > MaxRangeDays
            ? [new FieldError("To", $"The period cannot be longer than {MaxRangeDays} days.")]
            : [];
    }
}
