using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Platinum.Leave.Domain.WorkSchedules;

/// <summary>
/// Works out the shift an employee is scheduled to work on each date, on demand; nothing is stored per day.
/// <para>
/// Rule (agreed 2026-10-20): the employee's current rotation applies to every date. The rotation's enabled weeks,
/// in week number order, repeat continuously. The week containing the joining date (Monday to Sunday) is the
/// employee's start week, and each following calendar week moves to the next enabled week, wrapping after the last.
/// Dates before the joining date count backwards the same way. A shift with more than 0 hours worked is a working
/// day; 0 hours (e.g. "Day Off") is an off day.
/// </para>
/// <para>
/// Payroll_ShiftRotation.NoOfWeeks is not used (it is 0 on most rotations); the enabled week rows define the cycle.
/// Public holidays are not part of the schedule: leave day rules apply them separately.
/// </para>
/// Any inconsistency in the definitions is returned as a <see cref="ScheduleError"/>; no shift is ever guessed.
/// </summary>
public static class WorkScheduleResolver
{
    public static WorkScheduleResult Resolve(
        EmployeeScheduleFacts employee,
        RotationDefinition? rotation,
        IReadOnlyDictionary<int, ShiftDefinition> shifts,
        DateOnly from,
        DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(shifts);
        if (to < from)
        {
            throw new ArgumentException("The range end cannot be before its start.", nameof(to));
        }

        if (employee.ShiftRotationId is null)
        {
            return WorkScheduleResult.Failed(ScheduleProblem.NoRotation, "The employee has no shift rotation.");
        }

        if (rotation is null || rotation.Id != employee.ShiftRotationId)
        {
            return WorkScheduleResult.Failed(
                ScheduleProblem.RotationNotFound,
                $"The employee's shift rotation {employee.ShiftRotationId} does not exist.");
        }

        if (employee.JoiningDate is not DateOnly joiningDate)
        {
            return WorkScheduleResult.Failed(ScheduleProblem.NoJoiningDate, "The employee has no joining date to start the rotation from.");
        }

        if (employee.StartWeekId is null)
        {
            return WorkScheduleResult.Failed(ScheduleProblem.NoStartWeek, $"The employee has no start week in rotation '{rotation.Name}'.");
        }

        var weeks = rotation.Weeks.Where(week => week.Enabled).OrderBy(week => week.WeekNo).ThenBy(week => week.Id).ToList();
        if (weeks.Count == 0)
        {
            return WorkScheduleResult.Failed(ScheduleProblem.NoEnabledWeeks, $"Shift rotation '{rotation.Name}' has no enabled weeks.");
        }

        if (weeks.GroupBy(week => week.WeekNo).Any(group => group.Count() > 1))
        {
            return WorkScheduleResult.Failed(
                ScheduleProblem.DuplicateWeekNumbers,
                $"Shift rotation '{rotation.Name}' has more than one enabled week with the same week number.");
        }

        var startIndex = weeks.FindIndex(week => week.Id == employee.StartWeekId);
        if (startIndex < 0)
        {
            return WorkScheduleResult.Failed(
                ScheduleProblem.StartWeekNotInRotation,
                $"The employee's start week {employee.StartWeekId} is not an enabled week of shift rotation '{rotation.Name}'.");
        }

        // Every shift of every enabled week must be usable, whatever range was asked for, so a broken rotation is
        // reported consistently instead of only for some dates.
        foreach (var week in weeks)
        {
            if (week.ShiftIds.Count != 7)
            {
                throw new ArgumentException($"Rotation week {week.Id} must have seven daily shifts.", nameof(rotation));
            }

            foreach (var shiftId in week.ShiftIds.Distinct())
            {
                if (!shifts.TryGetValue(shiftId, out var shift))
                {
                    return WorkScheduleResult.Failed(
                        ScheduleProblem.ShiftNotFound,
                        $"Week {week.WeekNo} of shift rotation '{rotation.Name}' uses shift {shiftId}, which does not exist.");
                }

                if (shift.HoursWorked is null)
                {
                    return WorkScheduleResult.Failed(
                        ScheduleProblem.ShiftHoursMissing,
                        $"Shift '{shift.Name.Trim()}' has no total hours worked, so it cannot tell a working day from an off day.");
                }
            }
        }

        var anchorMonday = MondayOf(joiningDate);
        var days = new List<ScheduledDay>(to.DayNumber - from.DayNumber + 1);
        for (var date = from; ; date = date.AddDays(1))
        {
            var weeksSinceAnchor = FloorDivide(date.DayNumber - anchorMonday.DayNumber, 7);
            var week = weeks[Modulo(startIndex + weeksSinceAnchor, weeks.Count)];
            var shift = shifts[week.ShiftIds[DayIndex(date)]];
            days.Add(new ScheduledDay(date, rotation.Id, week.Id, week.WeekNo, shift.Id, shift.Name.Trim(), shift.HoursWorked!.Value));

            if (date == to)
            {
                break;
            }
        }

        return new WorkScheduleResult(days, null, Fingerprint(employee, rotation, weeks, shifts));
    }

    /// <summary>Monday = 0 … Sunday = 6, the order of <see cref="RotationWeek.ShiftIds"/>.</summary>
    private static int DayIndex(DateOnly date) => ((int)date.DayOfWeek + 6) % 7;

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-DayIndex(date));

    private static int FloorDivide(int value, int divisor) => (int)Math.Floor(value / (double)divisor);

    private static int Modulo(int value, int divisor) => ((value % divisor) + divisor) % divisor;

    private static string Fingerprint(
        EmployeeScheduleFacts employee,
        RotationDefinition rotation,
        IReadOnlyList<RotationWeek> weeks,
        IReadOnlyDictionary<int, ShiftDefinition> shifts)
    {
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"rotation={rotation.Id};start={employee.StartWeekId};anchor={employee.JoiningDate:yyyy-MM-dd}");
        foreach (var week in weeks)
        {
            text.Append(CultureInfo.InvariantCulture, $";week={week.Id}:{week.WeekNo}:{string.Join(',', week.ShiftIds)}");
        }

        foreach (var shiftId in weeks.SelectMany(week => week.ShiftIds).Distinct().Order())
        {
            text.Append(CultureInfo.InvariantCulture, $";shift={shiftId}:{shifts[shiftId].HoursWorked!.Value.ToString("0.####", CultureInfo.InvariantCulture)}");
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
