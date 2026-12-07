namespace Platinum.Leave.Domain.PositionApprovals;

/// <summary>
/// dbo.Leave_PositionApprovalRole: the Leave approval roles of one position. Rights belong to the POSITION: whoever
/// holds it (the incumbent, or an active acting employee instead) has them. Both roles may be set. No effective
/// dates: a change applies when it is saved. Independent of Overtime's approval flags.
/// </summary>
public sealed class PositionApprovalRole
{
    private PositionApprovalRole()
    {
    }

    /// <summary>dbo.Payroll_Position.Position_ID.</summary>
    public int PositionId { get; private set; }

    public bool IsRecommender { get; private set; }

    public bool IsApprover { get; private set; }

    /// <summary>Optimistic concurrency token: 1 when created, +1 on every change.</summary>
    public int Version { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public static PositionApprovalRole Create(int positionId, bool isRecommender, bool isApprover, int createdBy, DateTime utcNow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(positionId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(createdBy);

        return new PositionApprovalRole
        {
            PositionId = positionId,
            IsRecommender = isRecommender,
            IsApprover = isApprover,
            Version = 1,
            CreatedBy = createdBy,
            CreatedDate = utcNow,
        };
    }

    public bool HasRoles(bool isRecommender, bool isApprover) => IsRecommender == isRecommender && IsApprover == isApprover;

    /// <summary>A copy with the new roles, the next version and the modified audit.</summary>
    public PositionApprovalRole WithRoles(bool isRecommender, bool isApprover, int modifiedBy, DateTime utcNow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modifiedBy);

        return new PositionApprovalRole
        {
            PositionId = PositionId,
            IsRecommender = isRecommender,
            IsApprover = isApprover,
            Version = Version + 1,
            CreatedBy = CreatedBy,
            CreatedDate = CreatedDate,
            ModifiedBy = modifiedBy,
            ModifiedDate = utcNow,
        };
    }
}

/// <summary>dbo.Leave_PositionApprovalRoleHistory: one row per saved change, with the previous and new values.</summary>
public sealed class PositionApprovalRoleHistory
{
    private PositionApprovalRoleHistory()
    {
    }

    public long Id { get; private set; }

    public int PositionId { get; private set; }

    /// <summary>Null when the change created the role row.</summary>
    public bool? PreviousIsRecommender { get; private set; }

    public bool IsRecommender { get; private set; }

    public bool? PreviousIsApprover { get; private set; }

    public bool IsApprover { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static PositionApprovalRoleHistory Record(PositionApprovalRole? previous, PositionApprovalRole current, int changedBy, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(current);

        return new PositionApprovalRoleHistory
        {
            PositionId = current.PositionId,
            PreviousIsRecommender = previous?.IsRecommender,
            IsRecommender = current.IsRecommender,
            PreviousIsApprover = previous?.IsApprover,
            IsApprover = current.IsApprover,
            ChangedBy = changedBy,
            ChangedDate = utcNow,
        };
    }
}

/// <summary>
/// dbo.Leave_MasterApproverHistory: one row per change of the Leave Master Approver position
/// (dbo.Payroll_LeaveSetup.MasterApproverPositionId). A null position means none.
/// </summary>
public sealed class MasterApproverHistory
{
    private MasterApproverHistory()
    {
    }

    public long Id { get; private set; }

    public int? PreviousPositionId { get; private set; }

    public int? PositionId { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static MasterApproverHistory Record(int? previousPositionId, int? positionId, int changedBy, DateTime utcNow)
    {
        if (previousPositionId == positionId)
        {
            throw new ArgumentException("A Master Approver history row records a change.", nameof(positionId));
        }

        return new MasterApproverHistory
        {
            PreviousPositionId = previousPositionId,
            PositionId = positionId,
            ChangedBy = changedBy,
            ChangedDate = utcNow,
        };
    }
}
