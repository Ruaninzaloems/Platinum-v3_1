namespace Platinum.Leave.Domain.WorkSchedules;

/// <summary>
/// dbo.Const_Shift: <see cref="HoursWorked"/> is TotalHoursWorked (excluding breaks); 0 means not worked, e.g. "Day Off".
/// <see cref="ShortName"/> (ShortDesc) and the start/end times are for display only.
/// </summary>
public sealed record ShiftDefinition(
    int Id,
    string Name,
    decimal? HoursWorked,
    string? ShortName = null,
    TimeOnly? StartTime = null,
    TimeOnly? EndTime = null);

/// <summary>One week of a rotation (dbo.Payroll_ShiftRotationDetail): the Const_Shift worked on each day, Monday first.</summary>
public sealed record RotationWeek(int Id, int WeekNo, bool Enabled, IReadOnlyList<int> ShiftIds);

/// <summary>dbo.Payroll_ShiftRotation with all its weeks, enabled or not.</summary>
public sealed record RotationDefinition(int Id, string Name, IReadOnlyList<RotationWeek> Weeks);

/// <summary>
/// The employee's current schedule settings from dbo.Payroll_Employee: the rotation (ShiftRotationID), the week the
/// employee started on (RotationID, a Payroll_ShiftRotationDetail row) and the joining date that anchors the rotation.
/// Payroll_Employee.ShiftID is not used: it mostly repeats the rotation ID and is not a Const_Shift ID.
/// </summary>
public sealed record EmployeeScheduleFacts(int EmployeeId, DateOnly? JoiningDate, int? ShiftRotationId, int? StartWeekId);

/// <summary>The shift an employee is scheduled to work on one date.</summary>
public sealed record ScheduledDay(DateOnly Date, int RotationId, int RotationWeekId, int WeekNo, int ShiftId, string ShiftName, decimal ScheduledHours)
{
    public bool IsWorkingDay => ScheduledHours > 0;
}

/// <summary>Why an employee's schedule cannot be worked out. Codes are stable: they are shown and may be stored.</summary>
public enum ScheduleProblem : byte
{
    NoRotation = 1,
    RotationNotFound = 2,
    NoJoiningDate = 3,
    NoStartWeek = 4,
    StartWeekNotInRotation = 5,
    NoEnabledWeeks = 6,
    DuplicateWeekNumbers = 7,
    ShiftNotFound = 8,
    ShiftHoursMissing = 9,
}

public sealed record ScheduleError(ScheduleProblem Problem, string Message);

/// <summary>
/// Either the scheduled days of the requested range or the reason none can be given. <see cref="Fingerprint"/>
/// identifies the definitions the days were worked out from (rotation weeks, shift hours, start week and anchor), so a
/// stored calculation can later be compared with the current definitions.
/// </summary>
public sealed record WorkScheduleResult(IReadOnlyList<ScheduledDay> Days, ScheduleError? Error, string? Fingerprint)
{
    public bool Succeeded => Error is null;

    internal static WorkScheduleResult Failed(ScheduleProblem problem, string message) => new([], new ScheduleError(problem, message), null);
}
