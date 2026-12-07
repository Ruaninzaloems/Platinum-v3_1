using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.PublicHolidays;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Domain.LeaveDays;

/// <summary>The Leave Type settings that decide which dates are charged and in which unit.</summary>
public sealed record LeaveDayRules(LeaveBaseType BaseType, bool IncludePublicHolidays, BalanceUnit Unit)
{
    public static LeaveDayRules For(LeaveType leaveType)
    {
        ArgumentNullException.ThrowIfNull(leaveType);
        return new LeaveDayRules(leaveType.LeaveBaseType, leaveType.IncludePublicHolidays, leaveType.BalanceUnit);
    }
}

/// <summary>The requested dates (inclusive). A half-day flag halves the first or last day; for one day either flag halves it.</summary>
public sealed record LeaveDayRequest(DateOnly From, DateOnly To, bool FirstDayIsHalfDay, bool LastDayIsHalfDay);

/// <summary>Why a requested date is not charged. Codes are stable: they are shown and will be stored per request day.</summary>
public enum DayExclusion : byte
{
    None = 0,

    /// <summary>Working Days leave: the employee's scheduled shift has no hours (e.g. "Day Off").</summary>
    OffDay = 1,

    /// <summary>Working Days leave, or Calendar Days leave without Include Public Holidays.</summary>
    PublicHoliday = 2,
}

/// <summary>
/// One requested date: what the employee was scheduled to work, whether it was a public holiday, and what was charged
/// under which rule. <see cref="Schedule"/> is null only for Calendar Days leave whose schedule could not be worked
/// out, because calendar days do not depend on it.
/// </summary>
public sealed record LeaveDayCharge(
    DateOnly Date,
    ScheduledDay? Schedule,
    ResolvedHoliday? PublicHoliday,
    decimal Portion,
    decimal ChargedUnits,
    DayExclusion Exclusion);

/// <summary>Why the request's days cannot be charged at all. Codes are stable.</summary>
public enum LeaveDayProblem : byte
{
    /// <summary>Working Days leave needs the employee's schedule, which could not be worked out.</summary>
    ScheduleUnavailable = 1,

    /// <summary>Calendar Days leave in hours: how many hours a calendar day is worth has not been decided yet.</summary>
    CalendarDayHoursUndefined = 2,
}

public sealed record LeaveDayError(LeaveDayProblem Problem, string Message, ScheduleError? ScheduleError = null);

public sealed record LeaveDayCalculation(
    LeaveDayRules Rules,
    IReadOnlyList<LeaveDayCharge> Days,
    decimal TotalUnits,
    string? ScheduleFingerprint,
    LeaveDayError? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>
/// Applies the Leave Type's base type rules to a request (agreed 2026-10-20, V3 "Leave Base Type Selection"):
/// <list type="bullet">
/// <item>Working Days: a date is charged when the employee's schedule says they work it and it is not a public
/// holiday. Days: 1 per date. Hours: the shift's hours worked on that date.</item>
/// <item>Calendar Days: every date from start to end is charged, weekends and off days included. Public holidays are
/// charged only when Include Public Holidays is ticked. Days: 1 per date. Hours: not decided yet, so the request is
/// refused with <see cref="LeaveDayProblem.CalendarDayHoursUndefined"/> rather than guessed.</item>
/// </list>
/// A half day charges half of what the full date would. Splitting the units over Leave Types (deduction priority) is a
/// separate step that works on this result.
/// </summary>
public static class LeaveDayCalculator
{
    public static LeaveDayCalculation Calculate(
        LeaveDayRules rules,
        LeaveDayRequest request,
        WorkScheduleResult schedule,
        IReadOnlyList<ResolvedHoliday> publicHolidays)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(publicHolidays);
        if (request.To < request.From)
        {
            throw new ArgumentException("The leave end date cannot be before its start date.", nameof(request));
        }

        if (rules.BaseType == LeaveBaseType.CalendarDays && rules.Unit == BalanceUnit.Hours)
        {
            return Failed(rules, new LeaveDayError(
                LeaveDayProblem.CalendarDayHoursUndefined,
                "This Leave Type counts calendar days in hours. How many hours a calendar day is worth has not been decided yet, so the leave cannot be calculated."));
        }

        if (rules.BaseType == LeaveBaseType.WorkingDays && !schedule.Succeeded)
        {
            return Failed(rules, new LeaveDayError(
                LeaveDayProblem.ScheduleUnavailable,
                $"Working days cannot be counted: {schedule.Error!.Message}",
                schedule.Error));
        }

        var scheduleByDate = schedule.Days.ToDictionary(day => day.Date);
        var holidayByDate = publicHolidays.ToDictionary(holiday => holiday.Date);
        var days = new List<LeaveDayCharge>();
        for (var date = request.From; ; date = date.AddDays(1))
        {
            var scheduled = scheduleByDate.GetValueOrDefault(date);
            if (rules.BaseType == LeaveBaseType.WorkingDays && scheduled is null)
            {
                throw new ArgumentException($"The schedule does not cover {date:yyyy-MM-dd}.", nameof(schedule));
            }

            var holiday = holidayByDate.GetValueOrDefault(date);
            var portion = IsHalfDay(request, date) ? 0.5m : 1m;
            var exclusion = Exclusion(rules, scheduled, holiday);
            var fullDayUnits = exclusion != DayExclusion.None ? 0m
                : rules.Unit == BalanceUnit.Hours ? scheduled!.ScheduledHours
                : 1m;
            days.Add(new LeaveDayCharge(date, scheduled, holiday, portion, fullDayUnits * portion, exclusion));

            if (date == request.To)
            {
                break;
            }
        }

        return new LeaveDayCalculation(rules, days, days.Sum(day => day.ChargedUnits), schedule.Fingerprint, null);
    }

    private static DayExclusion Exclusion(LeaveDayRules rules, ScheduledDay? scheduled, ResolvedHoliday? holiday) => rules.BaseType switch
    {
        LeaveBaseType.WorkingDays when !scheduled!.IsWorkingDay => DayExclusion.OffDay,
        LeaveBaseType.WorkingDays when holiday is not null => DayExclusion.PublicHoliday,
        LeaveBaseType.CalendarDays when holiday is not null && !rules.IncludePublicHolidays => DayExclusion.PublicHoliday,
        _ => DayExclusion.None,
    };

    private static bool IsHalfDay(LeaveDayRequest request, DateOnly date) =>
        (date == request.From && request.FirstDayIsHalfDay) || (date == request.To && request.LastDayIsHalfDay);

    private static LeaveDayCalculation Failed(LeaveDayRules rules, LeaveDayError error) => new(rules, [], 0m, null, error);
}
