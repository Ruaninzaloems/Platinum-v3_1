namespace Platinum.Leave.Domain.Employees;

/// <summary>Leave_EmployeeAssignment.AssignmentType; values match CK_Leave_EmployeeAssignment_Type.</summary>
public enum AssignmentType : byte
{
    /// <summary>The employee is on a V2 Leave Scheme for the period.</summary>
    Scheme = 1,

    /// <summary>An explicit, reasoned decision that the employee accrues no leave for the period.</summary>
    NotEntitled = 2,
}

/// <summary>Row status on the employee assignment tables. Only <see cref="Active"/> rows count as entitlement.</summary>
public enum AssignmentStatus : byte
{
    Active = 1,

    /// <summary>Additional Leave Types only: the employee's scheme provides the Leave Type for these dates.</summary>
    Superseded = 2,

    /// <summary>An explicit correction, kept with its history.</summary>
    Cancelled = 3,
}

/// <summary>
/// An employee's scheme or not-entitled period (dbo.Leave_EmployeeAssignment). Rows are never deleted: corrections
/// update them and cancellation marks them Cancelled, both with history.
/// </summary>
public sealed class EmployeeLeaveAssignment
{
    private EmployeeLeaveAssignment()
    {
    }

    public int Id { get; private set; }

    /// <summary>dbo.Payroll_Employee.Employee_ID.</summary>
    public int EmployeeId { get; private set; }

    public AssignmentType AssignmentType { get; private set; }

    /// <summary>dbo.Leave_Scheme.Id (V2); null when not entitled.</summary>
    public int? LeaveSchemeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public string? Reason { get; private set; }

    public AssignmentStatus Status { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    /// <summary>Concurrency version for clients; ModifiedDate moves forward on every update.</summary>
    public long Version => Configuration.LeaveTypes.AuditStamp.Version(CreatedDate, ModifiedDate);

    public bool Covers(DateOnly date) => StartDate <= date && date <= EndDate;

    /// <summary>A new Active assignment from validated <paramref name="details"/>; <paramref name="now"/> is UTC to the second.</summary>
    public static EmployeeLeaveAssignment Create(int employeeId, AssignmentDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new EmployeeLeaveAssignment
        {
            EmployeeId = employeeId,
            AssignmentType = details.AssignmentType ?? throw new ArgumentException("Validate the details first.", nameof(details)),
            LeaveSchemeId = details.LeaveSchemeId,
            StartDate = details.StartDate ?? throw new ArgumentException("Validate the details first.", nameof(details)),
            EndDate = details.End,
            Reason = details.TrimmedReason,
            Status = AssignmentStatus.Active,
            CreatedBy = userId,
            CreatedDate = now,
        };
    }

    /// <summary>A corrected copy (scheme, dates, reason; the type is fixed). Capture metadata is kept.</summary>
    public EmployeeLeaveAssignment WithChanges(AssignmentDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);
        var copy = Copy(userId, now);
        copy.LeaveSchemeId = details.LeaveSchemeId;
        copy.StartDate = details.StartDate ?? StartDate;
        copy.EndDate = details.End;
        copy.Reason = details.TrimmedReason;
        return copy;
    }

    /// <summary>A Cancelled copy: kept with its history, never counted again.</summary>
    public EmployeeLeaveAssignment Cancelled(int userId, DateTime now)
    {
        var copy = Copy(userId, now);
        copy.Status = AssignmentStatus.Cancelled;
        return copy;
    }

    public bool HasSameValues(AssignmentDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return LeaveSchemeId == details.LeaveSchemeId
            && StartDate == details.StartDate
            && EndDate == details.End
            && string.Equals(Reason, details.TrimmedReason, StringComparison.Ordinal);
    }

    // ModifiedDate always moves forward (by a second within the same second) so the stored version changes.
    private EmployeeLeaveAssignment Copy(int userId, DateTime now) => new()
    {
        Id = Id,
        EmployeeId = EmployeeId,
        AssignmentType = AssignmentType,
        LeaveSchemeId = LeaveSchemeId,
        StartDate = StartDate,
        EndDate = EndDate,
        Reason = Reason,
        Status = Status,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = userId,
        ModifiedDate = Configuration.LeaveTypes.AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
    };
}

/// <summary>
/// A Leave Type assigned to one employee outside their scheme (dbo.Leave_EmployeeLeaveType). Rows are never deleted:
/// a segment the scheme provides becomes Superseded, corrections update rows, splits add segments (SplitFromId) and
/// cancellation marks them Cancelled, always with history.
/// </summary>
public sealed class EmployeeExtraLeaveType
{
    private EmployeeExtraLeaveType()
    {
    }

    public int Id { get; private set; }

    public int EmployeeId { get; private set; }

    /// <summary>dbo.Leave_Type.Id (V2).</summary>
    public int LeaveTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public AssignmentStatus Status { get; private set; }

    /// <summary>Set on Superseded rows: the Leave_SchemeLeaveType link that provides the entitlement instead.</summary>
    public int? SupersededBySchemeLinkId { get; private set; }

    public int? SplitFromId { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    /// <summary>Concurrency version for clients; ModifiedDate moves forward on every update.</summary>
    public long Version => Configuration.LeaveTypes.AuditStamp.Version(CreatedDate, ModifiedDate);

    public bool Covers(DateOnly date) => StartDate <= date && date <= EndDate;

    /// <summary>A new row for one planned segment; <paramref name="splitFromId"/> links later segments to the row they came from.</summary>
    public static EmployeeExtraLeaveType Create(
        int employeeId,
        int leaveTypeId,
        string reason,
        PlannedSegment segment,
        int? splitFromId,
        int userId,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new EmployeeExtraLeaveType
        {
            EmployeeId = employeeId,
            LeaveTypeId = leaveTypeId,
            StartDate = segment.StartDate,
            EndDate = segment.EndDate,
            Reason = reason.Trim(),
            Status = segment.Status,
            SupersededBySchemeLinkId = segment.SupersededByLinkId,
            SplitFromId = splitFromId,
            CreatedBy = userId,
            CreatedDate = now,
        };
    }

    /// <summary>A copy narrowed or re-statused to <paramref name="segment"/> (the first segment of a split or a status change).</summary>
    public EmployeeExtraLeaveType Reshaped(PlannedSegment segment, string? reason, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(segment);
        var copy = Copy(userId, now);
        copy.StartDate = segment.StartDate;
        copy.EndDate = segment.EndDate;
        copy.Status = segment.Status;
        copy.SupersededBySchemeLinkId = segment.SupersededByLinkId;
        copy.Reason = string.IsNullOrWhiteSpace(reason) ? Reason : reason.Trim();
        return copy;
    }

    /// <summary>A Cancelled copy: kept with its history, never counted again.</summary>
    public EmployeeExtraLeaveType Cancelled(int userId, DateTime now)
    {
        var copy = Copy(userId, now);
        copy.Status = AssignmentStatus.Cancelled;
        copy.SupersededBySchemeLinkId = null;
        return copy;
    }

    public bool Matches(PlannedSegment segment, string? reason)
    {
        ArgumentNullException.ThrowIfNull(segment);
        return StartDate == segment.StartDate && EndDate == segment.EndDate && Status == segment.Status
            && SupersededBySchemeLinkId == segment.SupersededByLinkId
            && (string.IsNullOrWhiteSpace(reason) || string.Equals(Reason, reason.Trim(), StringComparison.Ordinal));
    }

    // ModifiedDate always moves forward (by a second within the same second) so the stored version changes.
    private EmployeeExtraLeaveType Copy(int userId, DateTime now) => new()
    {
        Id = Id,
        EmployeeId = EmployeeId,
        LeaveTypeId = LeaveTypeId,
        StartDate = StartDate,
        EndDate = EndDate,
        Reason = Reason,
        Status = Status,
        SupersededBySchemeLinkId = SupersededBySchemeLinkId,
        SplitFromId = SplitFromId,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = userId,
        ModifiedDate = Configuration.LeaveTypes.AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
    };
}
