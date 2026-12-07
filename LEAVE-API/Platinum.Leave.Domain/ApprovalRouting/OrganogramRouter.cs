using System.Globalization;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Domain.ApprovalRouting;

/// <summary>
/// What routing and authority checks read: positions, who holds them on a date (an active acting employee replaces
/// the incumbent), the Leave roles, the shared reporting lines and the Leave Master Approver position.
/// </summary>
public interface IApprovalRoutingData
{
    /// <summary>Today's date (holders are evaluated on the action date).</summary>
    DateOnly Today { get; }

    int? MasterApproverPositionId { get; }

    /// <summary>The shared reporting table has rows Leave cannot read (non-numeric ids).</summary>
    bool HasUnreadableReportingRows { get; }

    bool PositionExists(int positionId);

    /// <summary>Enabled and not obsolete.</summary>
    bool IsPositionActive(int positionId);

    string DescriptionOf(int positionId);

    PositionHolder HolderOf(int positionId, DateOnly onDate);

    bool HasRole(int positionId, ApprovalStepRole role);

    /// <summary>The superior position(s) of <paramref name="positionId"/> on <paramref name="onDate"/>.</summary>
    IReadOnlyList<int> SuperiorsOn(int positionId, DateOnly onDate);

    /// <summary>The employee's current position and its department / division, or null when they have none.</summary>
    EmployeePlacement? PlacementOf(int employeeId);

    /// <summary>The active Configured Approval Workflow for the scope (exact division, department, then default).</summary>
    ResolvedWorkflow? WorkflowFor(ApprovalTransactionType type, int? departmentId, int? divisionId);
}

/// <summary>An employee's position (Payroll_Employee.PositionID) with its department and division.</summary>
public sealed record EmployeePlacement(int PositionId, int? DepartmentId, int? DivisionId);

/// <summary>The workflow that applies, how it matched, and its levels (level 1 first).</summary>
public sealed record ResolvedWorkflow(ApprovalWorkflow Workflow, WorkflowMatch Match, IReadOnlyList<WorkflowLevel> Levels);

/// <summary>The position an organogram level is routed to, or why it could not be routed.</summary>
/// <param name="PassedOver">Positions passed over on the way up, with the reason (for the log).</param>
public sealed record OrganogramRoute(int? PositionId, RoutingExceptionCode? Code, string Message, IReadOnlyList<string> PassedOver)
{
    public bool Found => PositionId is not null;
}

/// <summary>
/// Organogram routing: from the position above <c>start</c>, upwards through the shared reporting lines as at a date,
/// to the first position that has the required Leave role and is occupied (an active acting appointment counts).
/// Positions without the role, disabled or obsolete, or vacant are passed over. The requester is NOT treated specially
/// here: self-approval is decided when the level becomes current (the whole level is then skipped).
/// </summary>
public static class OrganogramRouter
{
    public static OrganogramRoute Find(IApprovalRoutingData data, int start, ApprovalStepRole role, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(data);

        var roleName = role == ApprovalStepRole.LeaveApprover ? "Leave Approver" : "Leave Recommender";
        var passed = new List<string>();
        var visited = new HashSet<int> { start };
        var current = start;
        while (true)
        {
            var superiors = data.SuperiorsOn(current, date);
            if (superiors.Count > 1)
            {
                return new(null, RoutingExceptionCode.MultipleSuperiors,
                    $"{Name(data, current)} reports to more than one position on {Date(date)}: {string.Join(", ", superiors.Select(s => Name(data, s)))}.",
                    passed);
            }

            if (superiors.Count == 0)
            {
                return data.HasUnreadableReportingRows
                    ? new(null, RoutingExceptionCode.UnreadableConfiguration,
                        $"No eligible {roleName} was found above {Name(data, start)}, and some shared reporting lines cannot be read, so one may be missing.",
                        passed)
                    : new(null, RoutingExceptionCode.NoEligiblePositionAbove,
                        $"No eligible {roleName} was found above {Name(data, start)} (top of the hierarchy reached at {Name(data, current)}).",
                        passed);
            }

            var superior = superiors[0];
            if (!visited.Add(superior))
            {
                return new(null, RoutingExceptionCode.ReportingCycle,
                    $"The reporting lines above {Name(data, start)} form a cycle at {Name(data, superior)}.",
                    passed);
            }

            var reason = Ineligibility(data, superior, role, date);
            if (reason is null)
            {
                return new(superior, null, $"Routed to {Name(data, superior)}.", passed);
            }

            passed.Add($"{Name(data, superior)}: {reason}");
            current = superior;
        }
    }

    private static string? Ineligibility(IApprovalRoutingData data, int positionId, ApprovalStepRole role, DateOnly date)
    {
        if (!data.PositionExists(positionId))
        {
            return "position not found";
        }

        if (!data.IsPositionActive(positionId))
        {
            return "disabled or obsolete";
        }

        if (!data.HasRole(positionId, role))
        {
            return role == ApprovalStepRole.LeaveApprover ? "not a Leave Approver" : "not a Leave Recommender";
        }

        var holder = data.HolderOf(positionId, date);
        return holder.IsAmbiguous ? "more than one active acting appointment" : holder.IsVacant ? "vacant" : null;
    }

    internal static string Name(IApprovalRoutingData data, int positionId) =>
        $"{data.DescriptionOf(positionId).Trim()} ({positionId.ToString(CultureInfo.InvariantCulture)})";

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
