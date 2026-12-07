using System.Globalization;
using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Domain.Employees;

/// <summary>User-entered values of a scheme or not-entitled assignment. A null EndDate means open-ended.</summary>
public sealed record AssignmentDetails(
    AssignmentType? AssignmentType,
    int? LeaveSchemeId,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Reason)
{
    public const int ReasonMaxLength = 500;
    public static readonly DateOnly OpenEnd = new(9999, 12, 31);

    public string? TrimmedReason => string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim();

    public DateOnly End => EndDate ?? OpenEnd;

    /// <summary>Checks the values on their own; employee, scheme and overlap checks are in <see cref="AssignmentRules"/>.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (AssignmentType is not Employees.AssignmentType type || !Enum.IsDefined(type))
        {
            errors.Add(new(nameof(AssignmentType), "Choose a scheme or Not Entitled."));
        }
        else if (type == Employees.AssignmentType.Scheme && LeaveSchemeId is null)
        {
            errors.Add(new(nameof(LeaveSchemeId), "Leave Scheme is required."));
        }
        else if (type == Employees.AssignmentType.NotEntitled && LeaveSchemeId is not null)
        {
            errors.Add(new(nameof(LeaveSchemeId), "A Not Entitled decision has no scheme."));
        }
        else if (type == Employees.AssignmentType.NotEntitled && TrimmedReason is null)
        {
            errors.Add(new(nameof(Reason), "A reason is required for a Not Entitled decision."));
        }

        if (StartDate is not DateOnly start)
        {
            errors.Add(new(nameof(StartDate), "Start Date is required."));
        }
        else if (EndDate is DateOnly end && end < start)
        {
            errors.Add(new(nameof(EndDate), "End Date cannot be before Start Date."));
        }

        if (TrimmedReason?.Length > ReasonMaxLength)
        {
            errors.Add(new(nameof(Reason), $"Reason cannot be longer than {ReasonMaxLength} characters."));
        }

        return errors;
    }
}

/// <summary>Kind of row in dbo.Leave_EmployeeAssignmentHistory; values match its CHECK constraint.</summary>
public enum AssignmentChangeType : byte
{
    Created = 1,
    Updated = 2,

    /// <summary>Only the end date moved earlier.</summary>
    Ended = 3,
    Cancelled = 4,
}

/// <summary>Snapshot of an assignment after a change (dbo.Leave_EmployeeAssignmentHistory).</summary>
public sealed class EmployeeLeaveAssignmentHistory
{
    private EmployeeLeaveAssignmentHistory()
    {
    }

    public long Id { get; private set; }

    public int EmployeeAssignmentId { get; private set; }

    public int EmployeeId { get; private set; }

    public AssignmentChangeType ChangeType { get; private set; }

    /// <summary>The local date the change was made.</summary>
    public DateOnly EffectiveDate { get; private set; }

    public AssignmentType AssignmentType { get; private set; }

    public int? LeaveSchemeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public string? Reason { get; private set; }

    public AssignmentStatus Status { get; private set; }

    /// <summary>Why this change was made (mandatory for backdating, corrections, changes and cancellations).</summary>
    public string? ChangeReason { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    /// <summary>dbo.Leave_SchemeChange.Id when an approved scheme change wrote this row (script 25).</summary>
    public int? SchemeChangeId { get; private set; }

    public static EmployeeLeaveAssignmentHistory Capture(
        EmployeeLeaveAssignment assignment,
        AssignmentChangeType changeType,
        DateOnly effectiveDate,
        string? changeReason,
        int changedBy,
        DateTime changedDate,
        int? schemeChangeId = null)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (assignment.Id <= 0)
        {
            throw new InvalidOperationException("Save the assignment before recording its history.");
        }

        return new EmployeeLeaveAssignmentHistory
        {
            EmployeeAssignmentId = assignment.Id,
            EmployeeId = assignment.EmployeeId,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            AssignmentType = assignment.AssignmentType,
            LeaveSchemeId = assignment.LeaveSchemeId,
            StartDate = assignment.StartDate,
            EndDate = assignment.EndDate,
            Reason = assignment.Reason,
            Status = assignment.Status,
            ChangeReason = changeReason,
            ChangedBy = changedBy,
            ChangedDate = changedDate,
            SchemeChangeId = schemeChangeId,
        };
    }
}

/// <summary>
/// Checks a candidate assignment against the employee's CURRENT Payroll_Employee values, the V2 start date, the
/// scheme and the employee's other Active assignments, over the whole period. Condition of Service must match the
/// scheme exactly (no override). Historical employee attributes are not inferred: a backdated assignment is checked
/// with today's Condition of Service.
/// </summary>
public static class AssignmentRules
{
    public static IReadOnlyList<FieldError> Validate(
        AssignmentDetails details,
        EmployeeFacts employee,
        IEnumerable<EmployeeLeaveAssignment> otherActiveAssignments,
        SchemeFacts? scheme,
        DateOnly? v2StartDate,
        IReadOnlyDictionary<int, string> conditionsOfService)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(otherActiveAssignments);
        ArgumentNullException.ThrowIfNull(conditionsOfService);

        var errors = new List<FieldError>();
        if (details.StartDate is not DateOnly start)
        {
            return errors;
        }

        var end = details.End;
        var joining = employee.JoiningDate ?? DateOnly.MinValue;
        var employmentEnd = employee.EndDate ?? AssignmentDetails.OpenEnd;

        if (v2StartDate is not DateOnly v2)
        {
            errors.Add(new(string.Empty, "Set the V2 leave start date in Leave Setup before assigning employees."));
        }
        else if (start < v2)
        {
            errors.Add(new(nameof(AssignmentDetails.StartDate), $"Start Date cannot be before the V2 leave start date ({Date(v2)})."));
        }

        if (start < joining)
        {
            errors.Add(new(nameof(AssignmentDetails.StartDate), $"Start Date cannot be before the employee's joining date ({Date(joining)})."));
        }

        if (end > employmentEnd)
        {
            errors.Add(new(nameof(AssignmentDetails.EndDate), details.EndDate is null
                ? $"The employee's employment ends on {Date(employmentEnd)}; enter an End Date on or before it."
                : $"End Date cannot be after the employee's employment end date ({Date(employmentEnd)})."));
        }

        if (start > employmentEnd)
        {
            errors.Add(new(nameof(AssignmentDetails.StartDate), $"Start Date cannot be after the employee's employment end date ({Date(employmentEnd)})."));
        }

        if (details.AssignmentType == AssignmentType.Scheme)
        {
            if (scheme is null)
            {
                errors.Add(new(nameof(AssignmentDetails.LeaveSchemeId), "Select a valid Leave Scheme."));
            }
            else
            {
                if (start < scheme.StartDate || end > scheme.EndDate)
                {
                    errors.Add(new(nameof(AssignmentDetails.LeaveSchemeId),
                        $"{scheme.Description} is valid {Period(scheme.StartDate, scheme.EndDate)}; the whole assignment must fall within it."));
                }

                if (employee.ConditionOfServiceId != scheme.ConditionOfServiceId)
                {
                    errors.Add(new(nameof(AssignmentDetails.LeaveSchemeId),
                        $"{scheme.Description} is for {Condition(scheme.ConditionOfServiceId, conditionsOfService)}; the employee's current Condition of Service is " +
                        $"{(employee.ConditionOfServiceId is int cos ? Condition(cos, conditionsOfService) : "not set")}."));
                }
            }
        }

        var overlap = otherActiveAssignments
            .Where(a => a.Status == AssignmentStatus.Active && a.StartDate <= end && start <= a.EndDate)
            .OrderBy(a => a.StartDate)
            .FirstOrDefault();
        if (overlap is not null)
        {
            errors.Add(new(nameof(AssignmentDetails.StartDate),
                $"The period overlaps the existing assignment {Period(overlap.StartDate, overlap.EndDate)}; an employee has one assignment per date."));
        }

        return errors;
    }

    public static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string Period(DateOnly from, DateOnly to) =>
        to == AssignmentDetails.OpenEnd ? $"from {Date(from)}" : $"{Date(from)} to {Date(to)}";

    private static string Condition(int id, IReadOnlyDictionary<int, string> names) =>
        names.GetValueOrDefault(id) ?? $"Condition of Service {id.ToString(CultureInfo.InvariantCulture)}";
}
