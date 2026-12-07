using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Domain.ApprovalRouting;

namespace Platinum.Leave.Application.Workspace;

/// <summary>Employees' current positions (dbo.Payroll_Employee.PositionID), read in bulk.</summary>
public interface IEmployeePositionDirectory
{
    /// <summary>Employees whose current position is one of <paramref name="positionIds"/>.</summary>
    Task<IReadOnlyList<(int EmployeeId, int PositionId)>> GetEmployeesInPositionsAsync(IReadOnlyCollection<int> positionIds, CancellationToken cancellationToken);

    /// <summary>The current position of each employee that has one.</summary>
    Task<IReadOnlyDictionary<int, int>> GetPositionsOfAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);
}

/// <summary>How much of a transaction a user may see.</summary>
public enum TransactionAccessLevel
{
    None = 0,

    /// <summary>Header, dates and units, approval chain and timeline; no reason, notes, balances or documents.</summary>
    Limited = 1,

    /// <summary>Everything, including the reason, notes, balances and documents.</summary>
    Full = 2,
}

/// <summary>Why the user may see a transaction (any combination).</summary>
/// <param name="Approver">The user holds today a position of the pending level: the authority to decide it now.</param>
/// <param name="ApprovalChain">
/// The user holds today a position routed to another level or an earlier round, or acted on the transaction before.
/// Authority belongs to positions, so this gives the summary and approval history only, never the documents.
/// </param>
public sealed record TransactionAccess(
    bool Own,
    bool Approver,
    bool ApprovalChain,
    bool Hr,
    bool MasterApprover,
    bool Manager,
    bool Setup)
{
    public static TransactionAccess Denied { get; } = new(false, false, false, false, false, false, false);

    /// <summary>
    /// Own, current approver, HR (by its existing permission) and the Master Approver see everything. Previous approvers
    /// and other positions in the chain, managers (team view) and Leave Setup users see the transaction and its approval
    /// history, but never the reason, notes, balances or documents.
    /// </summary>
    public TransactionAccessLevel Level =>
        Own || Approver || Hr || MasterApprover ? TransactionAccessLevel.Full
        : ApprovalChain || Manager || Setup ? TransactionAccessLevel.Limited
        : TransactionAccessLevel.None;

    public bool IsFull => Level == TransactionAccessLevel.Full;
}

/// <summary>
/// The signed-in user's relationships, resolved once per request from today's position holders (an active acting
/// employee replaces the incumbent; terminated employees hold nothing) and the shared reporting lines in force today.
/// </summary>
public sealed class Viewer
{
    public Viewer(
        int userId,
        int? employeeId,
        IReadOnlySet<int> permissions,
        IReadOnlyList<int> heldPositions,
        bool isMasterApprover,
        IReadOnlySet<int> teamEmployeeIds)
    {
        UserId = userId;
        EmployeeId = employeeId;
        Permissions = permissions;
        HeldPositions = heldPositions;
        IsMasterApprover = isMasterApprover;
        TeamEmployeeIds = teamEmployeeIds;
    }

    public int UserId { get; }

    /// <summary>The employee linked to the user (User_UserDetail.EmpID), or null.</summary>
    public int? EmployeeId { get; }

    public IReadOnlySet<int> Permissions { get; }

    /// <summary>Positions whose authority the user holds today.</summary>
    public IReadOnlyList<int> HeldPositions { get; }

    public bool IsMasterApprover { get; }

    /// <summary>
    /// Employees whose current position is below a position the user holds today (direct and indirect reports):
    /// viewing only, never approval authority.
    /// </summary>
    public IReadOnlySet<int> TeamEmployeeIds { get; }

    public bool Has(int permission) => Permissions.Contains(permission);

    public bool IsLeaveSetup => Has(LeavePermissions.LeaveSetup);

    /// <summary>
    /// HR rights over a transaction kind: Capture Leave for requests, Leave Adjustments for adjustments, Scheme Changes for
    /// scheme changes, and for a bulk upload batch the upload permission of its type (<paramref name="batchPermission"/>).
    /// </summary>
    public bool IsHrFor(ApprovalSubjectRef subject, int? batchPermission = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.IsBatch)
        {
            return batchPermission is int permission && Has(permission);
        }

        return Has(subject.IsRequest ? LeavePermissions.CaptureLeave : subject.IsSchemeChange ? LeavePermissions.SchemeChanges : LeavePermissions.LeaveAdjustments);
    }

    /// <summary>
    /// What this user may see of a transaction of <paramref name="employeeId"/>, given its approval rounds and log.
    /// A (current) approver holds today a position of the pending level of the current round, the same holder rule the
    /// engine applies to Approve and Decline. Holding another routed position, or having acted before, gives the
    /// approval chain view only: authority, and with it document access, stays with the position's current holder.
    /// Manager visibility covers leave requests only. A bulk upload batch has no employee: "own" is its uploader
    /// (<paramref name="uploadedBy"/>), HR the users with its upload permission. A transaction of a batch is passed with
    /// the batch's rounds and log, whose approvers decide it.
    /// </summary>
    public TransactionAccess AccessTo(
        ApprovalSubjectRef subject,
        int? employeeId,
        IReadOnlyList<ApprovalInstance> rounds,
        IReadOnlyList<ApprovalEvent> events,
        int? uploadedBy = null,
        int? batchPermission = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(events);

        var own = subject.IsBatch ? uploadedBy == UserId : EmployeeId is int self && self == employeeId;
        var held = HeldPositions.ToHashSet();
        var pendingStep = rounds.FirstOrDefault(r => r.Status != ApprovalInstanceStatus.Superseded) is { IsPending: true } current
            && current.CurrentStep is { Status: ApprovalStepStatus.Pending } step
            ? step
            : null;
        var approver = !own && EmployeeId is not null && pendingStep is not null && pendingStep.Positions.Any(p => held.Contains(p.PositionId));
        var chain = !own && !approver && EmployeeId is int me
            && (rounds.SelectMany(r => r.Steps).SelectMany(s => s.Positions).Any(p => held.Contains(p.PositionId))
                || events.Any(e => e.ActorEmployeeId == me));
        return new TransactionAccess(
            own,
            approver,
            chain,
            IsHrFor(subject, batchPermission),
            IsMasterApprover,
            subject.IsRequest && employeeId is int employee && TeamEmployeeIds.Contains(employee),
            IsLeaveSetup && rounds.Count > 0);
    }
}
