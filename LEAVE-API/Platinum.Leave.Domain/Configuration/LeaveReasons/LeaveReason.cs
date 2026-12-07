using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Domain.Configuration.LeaveReasons;

/// <summary>The user-editable values of a Reason for Leave. <see cref="LeaveTypeId"/> is fixed once the reason exists.</summary>
public sealed record LeaveReasonDetails(int? LeaveTypeId, string? Description, bool Enabled)
{
    public const int DescriptionMaxLength = 200;

    public string? TrimmedDescription => Description?.Trim();

    /// <summary>Checks the values on their own; the Leave Type and duplicates are checked against stored data separately.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (LeaveTypeId is null)
        {
            errors.Add(new(nameof(LeaveTypeId), "Leave Type is required."));
        }

        var description = TrimmedDescription;
        if (string.IsNullOrEmpty(description))
        {
            errors.Add(new(nameof(Description), "Description is required."));
        }
        else if (description.Length > DescriptionMaxLength)
        {
            errors.Add(new(nameof(Description), $"Description cannot be longer than {DescriptionMaxLength} characters."));
        }

        return errors;
    }
}

/// <summary>
/// A Reason for Leave offered on leave requests for one V2 Leave Type (dbo.Leave_Reason). Reasons are disabled, never
/// deleted, and keep their Leave Type for life. ModifiedDate is the concurrency token: every update moves it forward.
/// </summary>
public sealed class LeaveReason
{
    private LeaveReason()
    {
    }

    public int Id { get; private set; }

    /// <summary>dbo.Leave_Type.Id (V2).</summary>
    public int LeaveTypeId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public bool Enabled { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public LeaveReasonDetails Details => new(LeaveTypeId, Description, Enabled);

    /// <summary>A new reason from validated <paramref name="details"/>; <paramref name="now"/> is UTC to the second.</summary>
    public static LeaveReason Create(LeaveReasonDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new LeaveReason
        {
            LeaveTypeId = details.LeaveTypeId ?? throw new ArgumentException("Validate the details first.", nameof(details)),
            Description = details.TrimmedDescription!,
            Enabled = details.Enabled,
            CreatedBy = userId,
            CreatedDate = now,
        };
    }

    public bool HasSameValues(LeaveReasonDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return string.Equals(Description, details.TrimmedDescription, StringComparison.Ordinal) && Enabled == details.Enabled;
    }

    /// <summary>
    /// A copy carrying the new description and Enabled flag, modified by <paramref name="userId"/>. The Leave Type and the
    /// capture metadata are kept. ModifiedDate always advances (by a second when saved within the same second), so the
    /// stored value differs from the version the user opened.
    /// </summary>
    public LeaveReason WithChanges(LeaveReasonDetails details, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(details);
        return new LeaveReason
        {
            Id = Id,
            LeaveTypeId = LeaveTypeId,
            Description = details.TrimmedDescription!,
            Enabled = details.Enabled,
            CreatedBy = CreatedBy,
            CreatedDate = CreatedDate,
            ModifiedBy = userId,
            ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
        };
    }
}

/// <summary>Kind of change in dbo.Leave_ReasonHistory; values match CK_Leave_ReasonHistory_ChangeType.</summary>
public enum LeaveReasonChangeType : byte
{
    Created = 1,

    /// <summary>The description changed (Enabled unchanged).</summary>
    Updated = 2,
    Enabled = 3,
    Disabled = 4,
}

/// <summary>Full snapshot of a reason after a change (dbo.Leave_ReasonHistory).</summary>
public sealed class LeaveReasonHistory
{
    private LeaveReasonHistory()
    {
    }

    public long Id { get; private set; }

    public int LeaveReasonId { get; private set; }

    public LeaveReasonChangeType ChangeType { get; private set; }

    /// <summary>The local date the change was made and took effect.</summary>
    public DateOnly EffectiveDate { get; private set; }

    public int LeaveTypeId { get; private set; }

    public string Description { get; private set; } = string.Empty;

    public bool Enabled { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static LeaveReasonHistory Capture(
        LeaveReason reason,
        LeaveReasonChangeType changeType,
        DateOnly effectiveDate,
        int changedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (reason.Id <= 0)
        {
            throw new InvalidOperationException("Save the reason before recording its history.");
        }

        return new LeaveReasonHistory
        {
            LeaveReasonId = reason.Id,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            LeaveTypeId = reason.LeaveTypeId,
            Description = reason.Description,
            Enabled = reason.Enabled,
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }

    public static LeaveReasonChangeType ChangeTypeFor(LeaveReason before, LeaveReason after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return before.Enabled == after.Enabled
            ? LeaveReasonChangeType.Updated
            : after.Enabled ? LeaveReasonChangeType.Enabled : LeaveReasonChangeType.Disabled;
    }
}
