namespace Platinum.Leave.Domain.Configuration.LeaveSchemes;

/// <summary>Full snapshot of a scheme header after a change (dbo.Leave_SchemeHistory).</summary>
public sealed class LeaveSchemeHistory
{
    private LeaveSchemeHistory()
    {
    }

    public long Id { get; private set; }

    public int LeaveSchemeId { get; private set; }

    public SchemeChangeType ChangeType { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public string Description { get; private set; } = string.Empty;

    /// <summary>Payroll_ConditionOfService.ConditionOfService_ID.</summary>
    public int ConditionOfServiceId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static LeaveSchemeHistory Capture(LeaveScheme scheme, SchemeChangeType changeType, DateOnly effectiveDate, int changedBy, DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        if (scheme.Id <= 0)
        {
            throw new InvalidOperationException("Save the scheme before recording its history.");
        }

        return new LeaveSchemeHistory
        {
            LeaveSchemeId = scheme.Id,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            Description = scheme.Description,
            ConditionOfServiceId = scheme.ConditionOfServiceId,
            StartDate = scheme.StartDate,
            EndDate = scheme.EndDate,
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }
}

/// <summary>
/// Snapshot of a scheme's Leave Type link after a change (dbo.Leave_SchemeLeaveTypeHistory). For a physically deleted
/// link the snapshot holds the dates it had; LeaveSchemeLeaveTypeId has no FK so this survives the deletion.
/// </summary>
public sealed class LeaveSchemeLeaveTypeHistory
{
    private LeaveSchemeLeaveTypeHistory()
    {
    }

    public long Id { get; private set; }

    public int LeaveSchemeLeaveTypeId { get; private set; }

    public int LeaveSchemeId { get; private set; }

    public int LeaveTypeId { get; private set; }

    public SchemeLinkChangeType ChangeType { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static LeaveSchemeLeaveTypeHistory Capture(
        LeaveSchemeLeaveType link,
        SchemeLinkChangeType changeType,
        DateOnly effectiveDate,
        int changedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (link.Id <= 0 || link.LeaveSchemeId <= 0)
        {
            throw new InvalidOperationException("Save the link before recording its history.");
        }

        return new LeaveSchemeLeaveTypeHistory
        {
            LeaveSchemeLeaveTypeId = link.Id,
            LeaveSchemeId = link.LeaveSchemeId,
            LeaveTypeId = link.LeaveTypeId,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            StartDate = link.StartDate,
            EndDate = link.EndDate,
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }
}
