using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Domain.Configuration.LeaveSchemes;

/// <summary>
/// A Leave Type selected for a scheme, with its own validity (dbo.Leave_SchemeLeaveType). The Leave Type's rules apply
/// unchanged; the link only says when the type belongs to the scheme. Its Id stays stable for employee assignments.
/// </summary>
public sealed class LeaveSchemeLeaveType
{
    private LeaveSchemeLeaveType()
    {
    }

    public int Id { get; private set; }

    public int LeaveSchemeId { get; private set; }

    public int LeaveTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    /// <summary><see cref="ValueRules.OpenEndDate"/> when open-ended.</summary>
    public DateOnly EndDate { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public bool IsOpenEnded => EndDate == ValueRules.OpenEndDate;

    /// <summary>A link has taken effect once its start date is today or earlier.</summary>
    public bool HasTakenEffect(DateOnly today) => StartDate <= today;

    internal static LeaveSchemeLeaveType Create(int leaveSchemeId, int leaveTypeId, DateOnly start, DateOnly end, int userId, DateTime now) =>
        new()
        {
            LeaveSchemeId = leaveSchemeId,
            LeaveTypeId = leaveTypeId,
            StartDate = start,
            EndDate = end,
            CreatedBy = userId,
            CreatedDate = now,
        };

    /// <summary>Sets new dates; false when they are unchanged.</summary>
    internal bool SetDates(DateOnly start, DateOnly end, int userId, DateTime now)
    {
        if (start == StartDate && end == EndDate)
        {
            return false;
        }

        StartDate = start;
        EndDate = end;
        ModifiedBy = userId;
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate);
        return true;
    }
}
