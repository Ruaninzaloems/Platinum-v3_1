using System.Globalization;

namespace Platinum.Leave.Domain.Employees;

/// <summary>Employment status from Payroll_Employee's dates (its Enabled flag does not reflect termination).</summary>
public enum EmploymentStatus
{
    Active,
    NotStarted,
    Ended,

    /// <summary>The end date is before the joining date.</summary>
    DataError,
}

/// <summary>An employee's V2 leave configuration state.</summary>
public enum EmployeeLeaveState
{
    /// <summary>No active assignment covers the evaluation date.</summary>
    NotConfigured,

    /// <summary>An explicit, reasoned not-entitled assignment covers the evaluation date.</summary>
    NotEntitled,

    /// <summary>A valid scheme assignment covers the evaluation date.</summary>
    Assigned,

    /// <summary>An active assignment or additional Leave Type fails a current check.</summary>
    RequiresReview,
}

/// <summary>Current employee values from dbo.Payroll_Employee (the source of truth for current eligibility).</summary>
public sealed record EmployeeFacts(int EmployeeId, DateOnly? JoiningDate, DateOnly? EndDate, int? ConditionOfServiceId, int GenderId);

public sealed record SchemeLinkFacts(int Id, int LeaveTypeId, DateOnly StartDate, DateOnly EndDate);

public sealed record SchemeFacts(
    int Id,
    string Description,
    int ConditionOfServiceId,
    DateOnly StartDate,
    DateOnly EndDate,
    IReadOnlyList<SchemeLinkFacts> Links);

public sealed record LeaveTypeFacts(int Id, string Description, int? ApplicableGenderId, DateOnly StartDate, DateOnly EndDate, int LeaveClassificationId = 0);

/// <summary>Reference data shared by every employee evaluated at the same time.</summary>
/// <param name="V2StartDate">Payroll_LeaveSetup.LeaveStartDate; null when not set (no V2-start check is possible).</param>
public sealed record EvaluationContext(
    DateOnly Today,
    DateOnly? V2StartDate,
    IReadOnlyDictionary<int, SchemeFacts> Schemes,
    IReadOnlyDictionary<int, LeaveTypeFacts> LeaveTypes,
    IReadOnlyDictionary<int, string> ConditionsOfService);

/// <summary>Why a record needs review. <see cref="AssignmentId"/> or <see cref="ExtraId"/> identify the record concerned.</summary>
public sealed record ReviewReason(string Code, string Message, int? AssignmentId = null, int? ExtraId = null);

public sealed record ExtraLeaveTypeEvaluation(
    EmployeeExtraLeaveType Extra,
    string LeaveType,
    bool IsCurrent,
    IReadOnlyList<ReviewReason> Issues);

/// <param name="EvaluationDate">The date the state describes: today, moved into the employee's V2 employment period
/// (joining date or V2 start for future starters, end date for ended employees); null when there is no such period.</param>
/// <param name="Paused">The current scheme assignment is no longer valid: once requests and accruals exist they must be
/// paused for this employee, including additional Leave Types, until the scheme is resolved.</param>
public sealed record EmployeeLeaveEvaluation(
    EmploymentStatus EmploymentStatus,
    EmployeeLeaveState State,
    DateOnly? EvaluationDate,
    EmployeeLeaveAssignment? CurrentAssignment,
    EmployeeLeaveAssignment? NextAssignment,
    IReadOnlyList<ReviewReason> Reasons,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ExtraLeaveTypeEvaluation> Extras,
    bool Paused);

/// <summary>
/// Derives an employee's configuration state and review reasons from current Payroll_Employee values and the V2
/// assignment rows. Only Active rows count; Superseded and Cancelled rows are ignored. Whole periods are validated.
/// Condition of Service is checked with the employee's CURRENT value against assignments that are current or future;
/// past assignments are not judged by today's value, because historical attributes are not inferred.
/// </summary>
public static class EmployeeLeaveEvaluator
{
    private static readonly DateOnly OpenEnd = new(9999, 12, 31);

    public static EmployeeLeaveEvaluation Evaluate(
        EmployeeFacts employee,
        IEnumerable<EmployeeLeaveAssignment> assignments,
        IEnumerable<EmployeeExtraLeaveType> extras,
        EvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(extras);
        ArgumentNullException.ThrowIfNull(context);

        var today = context.Today;
        var reasons = new List<ReviewReason>();
        var notes = new List<string>();
        var joining = employee.JoiningDate ?? DateOnly.MinValue;
        var end = employee.EndDate ?? OpenEnd;

        var employment = EmploymentStatusOf(employee, today);
        if (employment == EmploymentStatus.DataError)
        {
            reasons.Add(new("EmploymentDates",
                $"The employee's end date ({Date(end)}) is before the joining date ({Date(joining)}). Correct the employee record in EMS."));
        }

        var earliest = context.V2StartDate is DateOnly v2 && v2 > joining ? v2 : joining;
        DateOnly? evaluationDate = end < earliest ? null : Clamp(today, earliest, end);
        if (evaluationDate is null && employment != EmploymentStatus.DataError)
        {
            notes.Add(context.V2StartDate is DateOnly v2Start
                ? $"Employment ended before the V2 leave start date ({Date(v2Start)}); no assignment is needed."
                : "Employment ended before it could be assigned.");
        }

        var active = assignments.Where(a => a.Status == AssignmentStatus.Active).OrderBy(a => a.StartDate).ThenBy(a => a.Id).ToList();
        CheckAssignments(employee, active, joining, end, evaluationDate ?? today, context, reasons);

        var current = evaluationDate is DateOnly at ? active.FirstOrDefault(a => a.Covers(at)) : null;
        var next = active.FirstOrDefault(a => a.StartDate > (evaluationDate ?? today));
        if (current is null && next is not null)
        {
            notes.Add($"The next assignment starts on {Date(next.StartDate)}.");
        }

        var extraEvaluations = extras
            .Where(x => x.Status == AssignmentStatus.Active)
            .OrderBy(x => x.StartDate)
            .Select(x => EvaluateExtra(employee, x, active, joining, end, evaluationDate, context))
            .ToList();

        var state = current is null ? EmployeeLeaveState.NotConfigured
            : current.AssignmentType == AssignmentType.NotEntitled ? EmployeeLeaveState.NotEntitled
            : EmployeeLeaveState.Assigned;
        if (reasons.Count > 0 || extraEvaluations.Any(x => x.Issues.Count > 0))
        {
            state = EmployeeLeaveState.RequiresReview;
        }

        var paused = current is { AssignmentType: AssignmentType.Scheme } && reasons.Any(r => r.AssignmentId == current.Id);
        return new EmployeeLeaveEvaluation(employment, state, evaluationDate, current, next, reasons, notes, extraEvaluations, paused);
    }

    public static EmploymentStatus EmploymentStatusOf(EmployeeFacts employee, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(employee);
        if (employee.EndDate is DateOnly end && employee.JoiningDate is DateOnly joining && end < joining)
        {
            return EmploymentStatus.DataError;
        }

        return employee.JoiningDate > today ? EmploymentStatus.NotStarted
            : employee.EndDate < today ? EmploymentStatus.Ended
            : EmploymentStatus.Active;
    }

    private static void CheckAssignments(
        EmployeeFacts employee,
        List<EmployeeLeaveAssignment> active,
        DateOnly joining,
        DateOnly end,
        DateOnly evaluationDate,
        EvaluationContext context,
        List<ReviewReason> reasons)
    {
        for (var i = 0; i < active.Count; i++)
        {
            var a = active[i];
            var period = Period(a.StartDate, a.EndDate);
            if (a.StartDate < joining || a.EndDate > end)
            {
                reasons.Add(new("AssignmentOutsideEmployment",
                    $"The assignment {period} falls outside the employment period {Period(joining, end)}.", a.Id));
            }

            if (context.V2StartDate is DateOnly v2 && a.StartDate < v2)
            {
                reasons.Add(new("AssignmentBeforeV2Start",
                    $"The assignment {period} starts before the V2 leave start date ({Date(v2)}).", a.Id));
            }

            if (i > 0 && a.StartDate <= active[i - 1].EndDate)
            {
                reasons.Add(new("OverlappingAssignments",
                    $"The assignment {period} overlaps the assignment {Period(active[i - 1].StartDate, active[i - 1].EndDate)}; only one may apply on a date.", a.Id));
            }

            if (a.AssignmentType != AssignmentType.Scheme)
            {
                continue;
            }

            if (a.LeaveSchemeId is not int schemeId || !context.Schemes.TryGetValue(schemeId, out var scheme))
            {
                reasons.Add(new("SchemeMissing", $"The scheme of the assignment {period} no longer exists.", a.Id));
                continue;
            }

            if (a.StartDate < scheme.StartDate || a.EndDate > scheme.EndDate)
            {
                reasons.Add(new("SchemeValidity",
                    $"{scheme.Description} is valid {Period(scheme.StartDate, scheme.EndDate)}, but the assignment is {period}.", a.Id));
            }

            // Current eligibility uses the current Condition of Service; past assignments are not judged by it.
            if (a.EndDate >= evaluationDate && employee.ConditionOfServiceId != scheme.ConditionOfServiceId)
            {
                reasons.Add(new("ConditionOfServiceMismatch",
                    $"{scheme.Description} is for {Condition(scheme.ConditionOfServiceId, context)}, but the employee's current Condition of Service is " +
                    $"{(employee.ConditionOfServiceId is int cos ? Condition(cos, context) : "not set")}.", a.Id));
            }
        }
    }

    /// <summary>
    /// The checks an additional Leave Type period must pass before it is saved: employment and V2 start, the Leave
    /// Type's validity and gender, and scheme-assignment coverage for the whole period (consecutive assignments are
    /// fine, gaps and Not Entitled periods are not), with each covering assignment itself valid. Overlap with what the
    /// scheme provides is not an issue here: those dates are split off as Superseded.
    /// </summary>
    public static IReadOnlyList<ReviewReason> ExtraIssues(
        EmployeeFacts employee,
        int leaveTypeId,
        DateOnly start,
        DateOnly endDate,
        IEnumerable<EmployeeLeaveAssignment> assignments,
        EvaluationContext context)
    {
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(context);

        var joining = employee.JoiningDate ?? DateOnly.MinValue;
        var end = employee.EndDate ?? OpenEnd;
        var active = assignments.Where(a => a.Status == AssignmentStatus.Active).OrderBy(a => a.StartDate).ThenBy(a => a.Id).ToList();
        var issues = ExtraChecks(employee, leaveTypeId, start, endDate, null, active, joining, end, context, includeSchemeDuplicates: false).Issues;

        // The covering scheme assignments must themselves be valid (no bypassing an invalid assignment).
        var assignmentReasons = new List<ReviewReason>();
        CheckAssignments(employee, active, joining, end, Clamp(context.Today, joining, end), context, assignmentReasons);
        var covering = active.Where(a => a.StartDate <= endDate && start <= a.EndDate).Select(a => a.Id).ToHashSet();
        foreach (var reason in assignmentReasons.Where(r => r.AssignmentId is int id && covering.Contains(id)))
        {
            issues.Add(reason with { Code = "CoveringAssignmentInvalid", Message = $"A covering assignment needs review: {reason.Message}" });
        }

        return issues;
    }

    private static ExtraLeaveTypeEvaluation EvaluateExtra(
        EmployeeFacts employee,
        EmployeeExtraLeaveType extra,
        List<EmployeeLeaveAssignment> active,
        DateOnly joining,
        DateOnly end,
        DateOnly? evaluationDate,
        EvaluationContext context)
    {
        var (name, issues) = ExtraChecks(employee, extra.LeaveTypeId, extra.StartDate, extra.EndDate, extra.Id, active, joining, end, context, includeSchemeDuplicates: true);
        var isCurrent = evaluationDate is DateOnly at && extra.Covers(at);
        return new ExtraLeaveTypeEvaluation(extra, name, isCurrent, issues);
    }

    private static (string Name, List<ReviewReason> Issues) ExtraChecks(
        EmployeeFacts employee,
        int leaveTypeId,
        DateOnly extraStart,
        DateOnly extraEnd,
        int? extraId,
        List<EmployeeLeaveAssignment> active,
        DateOnly joining,
        DateOnly end,
        EvaluationContext context,
        bool includeSchemeDuplicates)
    {
        var issues = new List<ReviewReason>();
        var period = Period(extraStart, extraEnd);
        context.LeaveTypes.TryGetValue(leaveTypeId, out var type);
        var name = type?.Description ?? $"Leave Type {leaveTypeId.ToString(CultureInfo.InvariantCulture)}";

        if (extraStart < joining || extraEnd > end)
        {
            issues.Add(new("ExtraOutsideEmployment", $"{name} {period} falls outside the employment period {Period(joining, end)}.", ExtraId: extraId));
        }

        if (context.V2StartDate is DateOnly v2 && extraStart < v2)
        {
            issues.Add(new("ExtraBeforeV2Start", $"{name} {period} starts before the V2 leave start date ({Date(v2)}).", ExtraId: extraId));
        }

        if (type is null)
        {
            issues.Add(new("ExtraLeaveTypeMissing", $"The Leave Type of the additional assignment {period} no longer exists.", ExtraId: extraId));
        }
        else
        {
            if (extraStart < type.StartDate || extraEnd > type.EndDate)
            {
                issues.Add(new("ExtraLeaveTypeValidity",
                    $"{name} is valid {Period(type.StartDate, type.EndDate)}, but the additional assignment is {period}.", ExtraId: extraId));
            }

            if (type.ApplicableGenderId is int gender && gender != employee.GenderId)
            {
                issues.Add(new("ExtraGender", $"{name} applies to a different gender than the employee's.", ExtraId: extraId));
            }
        }

        var schemeAssignments = active.Where(a => a.AssignmentType == AssignmentType.Scheme).ToList();
        if (FirstUncovered(extraStart, extraEnd, schemeAssignments) is DateOnly gap)
        {
            issues.Add(new("ExtraWithoutSchemeCoverage",
                $"{name} {period} needs a scheme assignment for its whole period; there is none on {Date(gap)}.", ExtraId: extraId));
        }

        foreach (var assignment in includeSchemeDuplicates ? schemeAssignments : [])
        {
            if (assignment.LeaveSchemeId is not int schemeId || !context.Schemes.TryGetValue(schemeId, out var scheme))
            {
                continue;
            }

            foreach (var link in scheme.Links.Where(l => l.LeaveTypeId == leaveTypeId))
            {
                var from = Max(Max(assignment.StartDate, link.StartDate), extraStart);
                var to = Min(Min(assignment.EndDate, link.EndDate), extraEnd);
                if (from <= to)
                {
                    issues.Add(new("ExtraDuplicatesScheme",
                        $"{scheme.Description} already provides {name} {Period(from, to)}; the additional assignment must not overlap it.", ExtraId: extraId));
                }
            }
        }

        return (name, issues);
    }

    /// <summary>The first date in the range not covered by any of the assignments, or null when fully covered.</summary>
    private static DateOnly? FirstUncovered(DateOnly from, DateOnly to, List<EmployeeLeaveAssignment> cover)
    {
        var cursor = from;
        foreach (var a in cover.OrderBy(a => a.StartDate))
        {
            if (a.StartDate > cursor)
            {
                break;
            }

            if (a.EndDate >= cursor)
            {
                if (a.EndDate >= to)
                {
                    return null;
                }

                cursor = a.EndDate.AddDays(1);
            }
        }

        return cursor;
    }

    private static string Condition(int id, EvaluationContext context) =>
        context.ConditionsOfService.GetValueOrDefault(id) ?? $"Condition of Service {id.ToString(CultureInfo.InvariantCulture)}";

    private static DateOnly Clamp(DateOnly value, DateOnly min, DateOnly max) => value < min ? min : value > max ? max : value;

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Period(DateOnly from, DateOnly to) =>
        to == OpenEnd ? $"from {Date(from)}" : $"{Date(from)} to {Date(to)}";
}
