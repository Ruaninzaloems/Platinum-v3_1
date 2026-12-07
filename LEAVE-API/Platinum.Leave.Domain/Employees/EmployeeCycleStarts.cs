using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Domain.Employees;

/// <summary>Where a cycle start date came from; values match CK_Leave_EmployeeCycleStart_Source (script 24).</summary>
public enum CycleStartSource : byte
{
    /// <summary>Entered by HR on Employee Leave Schemes.</summary>
    Manual = 1,

    /// <summary>Set by a posted scheme change (SourceId = the scheme change).</summary>
    SchemeChange = 2,

    /// <summary>Set with an additional Leave Type (SourceId = Leave_EmployeeLeaveType.Id).</summary>
    AdditionalLeaveType = 3,
}

/// <summary>Kind of row in dbo.Leave_EmployeeCycleStartHistory; values match its CHECK constraint (1-3).</summary>
public enum CycleStartChangeType : byte
{
    Created = 1,

    /// <summary>The date or the reason changed.</summary>
    Updated = 2,
    Cancelled = 3,
}

/// <summary>User-entered values of a cycle start date.</summary>
public sealed record CycleStartDetails(int? LeaveTypeId, DateOnly? StartDate, string? Reason)
{
    public string? TrimmedReason => string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim();

    /// <summary>Checks the values on their own; employee, entitlement and posting checks are made by the service.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (LeaveTypeId is null)
        {
            errors.Add(new(nameof(LeaveTypeId), "Select a Leave Type."));
        }

        if (StartDate is null)
        {
            errors.Add(new(nameof(StartDate), "Cycle Start Date is required."));
        }

        if (TrimmedReason is null)
        {
            errors.Add(new(nameof(Reason), "A reason is required."));
        }
        else if (TrimmedReason.Length > AssignmentDetails.ReasonMaxLength)
        {
            errors.Add(new(nameof(Reason), "Reason cannot be longer than 500 characters."));
        }

        return errors;
    }
}

/// <summary>
/// A cycle start date for one employee and Leave Type (dbo.Leave_EmployeeCycleStart, employment change design §6):
/// the Leave Type's Employee start date cycles restart on <see cref="StartDate"/>. Rows are never deleted: cancelling
/// keeps the row as Cancelled with its history.
/// </summary>
public sealed class EmployeeCycleStart
{
    private EmployeeCycleStart()
    {
    }

    public int Id { get; private set; }

    public int EmployeeId { get; private set; }

    /// <summary>dbo.Leave_Type.Id (V2).</summary>
    public int LeaveTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public CycleStartSource Source { get; private set; }

    public int? SourceId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    /// <summary>Active or Cancelled only.</summary>
    public AssignmentStatus Status { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    /// <summary>Concurrency version for clients; ModifiedDate moves forward on every update.</summary>
    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public static EmployeeCycleStart Create(
        int employeeId,
        int leaveTypeId,
        DateOnly startDate,
        string reason,
        CycleStartSource source,
        int? sourceId,
        int userId,
        DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if ((source == CycleStartSource.Manual) != (sourceId is null))
        {
            throw new ArgumentException("A manual cycle start date has no source; any other has one.", nameof(sourceId));
        }

        return new EmployeeCycleStart
        {
            EmployeeId = employeeId,
            LeaveTypeId = leaveTypeId,
            StartDate = startDate,
            Source = source,
            SourceId = sourceId,
            Reason = reason.Trim(),
            Status = AssignmentStatus.Active,
            CreatedBy = userId,
            CreatedDate = now,
        };
    }

    /// <summary>A copy with a new date and reason (the Leave Type is fixed).</summary>
    public EmployeeCycleStart Corrected(DateOnly startDate, string reason, int userId, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var copy = Copy(userId, now);
        copy.StartDate = startDate;
        copy.Reason = reason.Trim();
        return copy;
    }

    public EmployeeCycleStart Cancelled(int userId, DateTime now)
    {
        var copy = Copy(userId, now);
        copy.Status = AssignmentStatus.Cancelled;
        return copy;
    }

    // ModifiedDate always moves forward (by a second within the same second) so the stored version changes.
    private EmployeeCycleStart Copy(int userId, DateTime now) => new()
    {
        Id = Id,
        EmployeeId = EmployeeId,
        LeaveTypeId = LeaveTypeId,
        StartDate = StartDate,
        Source = Source,
        SourceId = SourceId,
        Reason = Reason,
        Status = Status,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = userId,
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
    };
}

/// <summary>Snapshot of a cycle start date after a change (dbo.Leave_EmployeeCycleStartHistory).</summary>
public sealed class EmployeeCycleStartHistory
{
    private EmployeeCycleStartHistory()
    {
    }

    public long Id { get; private set; }

    public int EmployeeCycleStartId { get; private set; }

    public int EmployeeId { get; private set; }

    public CycleStartChangeType ChangeType { get; private set; }

    public int LeaveTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public CycleStartSource Source { get; private set; }

    public int? SourceId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public AssignmentStatus Status { get; private set; }

    /// <summary>Why it was updated or cancelled (required then).</summary>
    public string? ChangeReason { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static EmployeeCycleStartHistory Capture(
        EmployeeCycleStart row,
        CycleStartChangeType changeType,
        string? changeReason,
        int changedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Id <= 0)
        {
            throw new InvalidOperationException("Save the cycle start date before recording its history.");
        }

        if (changeType != CycleStartChangeType.Created && string.IsNullOrWhiteSpace(changeReason))
        {
            throw new ArgumentException("A change reason is required.", nameof(changeReason));
        }

        return new EmployeeCycleStartHistory
        {
            EmployeeCycleStartId = row.Id,
            EmployeeId = row.EmployeeId,
            ChangeType = changeType,
            LeaveTypeId = row.LeaveTypeId,
            StartDate = row.StartDate,
            Source = row.Source,
            SourceId = row.SourceId,
            Reason = row.Reason,
            Status = row.Status,
            ChangeReason = string.IsNullOrWhiteSpace(changeReason) ? null : changeReason.Trim(),
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }
}

/// <summary>Active cycle start dates as the accrual and cycle-end calculations take them.</summary>
public static class CycleStartDates
{
    /// <summary>The employee's Active cycle start dates per Leave Type id, in date order.</summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<DateOnly>> ByLeaveType(IEnumerable<EmployeeCycleStart> rows, int employeeId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return rows
            .Where(r => r.EmployeeId == employeeId && r.Status == AssignmentStatus.Active)
            .GroupBy(r => r.LeaveTypeId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<DateOnly>)[.. g.Select(r => r.StartDate).Distinct().Order()]);
    }
}
