using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Domain.LeaveRequests;

/// <summary>A period in which the employee is entitled to a Leave Type, and where the entitlement comes from.</summary>
public sealed record EntitlementPeriod(int LeaveTypeId, DateOnly StartDate, DateOnly EndDate, int? LeaveSchemeId, int? ExtraLeaveTypeId);

/// <summary>
/// Which Leave Types an employee may take leave from, and when. Entitlement comes only from Active rows: a scheme
/// assignment, for each Leave Type its scheme links (within the scheme's validity), and additional Leave Types.
/// Superseded and Cancelled rows give nothing; Not Entitled assignments give nothing.
/// </summary>
public static class LeaveEntitlement
{
    public static IReadOnlyList<EntitlementPeriod> Periods(
        IEnumerable<EmployeeLeaveAssignment> assignments,
        IEnumerable<EmployeeExtraLeaveType> extras,
        IReadOnlyDictionary<int, SchemeFacts> schemes)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(extras);
        ArgumentNullException.ThrowIfNull(schemes);

        var periods = new List<EntitlementPeriod>();
        foreach (var assignment in assignments.Where(a => a.Status == AssignmentStatus.Active && a.AssignmentType == AssignmentType.Scheme))
        {
            if (assignment.LeaveSchemeId is not int schemeId || !schemes.TryGetValue(schemeId, out var scheme))
            {
                continue;
            }

            foreach (var link in scheme.Links)
            {
                var start = Max(assignment.StartDate, link.StartDate, scheme.StartDate);
                var end = Min(assignment.EndDate, link.EndDate, scheme.EndDate);
                if (start <= end)
                {
                    periods.Add(new EntitlementPeriod(link.LeaveTypeId, start, end, schemeId, null));
                }
            }
        }

        periods.AddRange(extras
            .Where(extra => extra.Status == AssignmentStatus.Active && extra.StartDate <= extra.EndDate)
            .Select(extra => new EntitlementPeriod(extra.LeaveTypeId, extra.StartDate, extra.EndDate, null, extra.Id)));

        return [.. periods.OrderBy(p => p.LeaveTypeId).ThenBy(p => p.StartDate)];
    }

    /// <summary>The first date in the range without entitlement to the Leave Type, or null when every date is covered.</summary>
    public static DateOnly? FirstUncoveredDate(IEnumerable<EntitlementPeriod> periods, int leaveTypeId, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(periods);
        var covering = periods.Where(p => p.LeaveTypeId == leaveTypeId).OrderBy(p => p.StartDate).ToList();
        var next = from;
        foreach (var period in covering)
        {
            if (period.StartDate > next)
            {
                break;
            }

            if (period.EndDate >= next)
            {
                if (period.EndDate >= to)
                {
                    return null;
                }

                next = period.EndDate.AddDays(1);
            }
        }

        return next;
    }

    private static DateOnly Max(params DateOnly[] dates) => dates.Max();

    private static DateOnly Min(params DateOnly[] dates) => dates.Min();
}
