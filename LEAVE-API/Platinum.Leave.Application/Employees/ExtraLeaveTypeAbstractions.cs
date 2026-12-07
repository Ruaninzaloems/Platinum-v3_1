using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>dbo.Leave_EmployeeLeaveType (additional Leave Types) and its history.</summary>
public interface IEmployeeExtraRepository
{
    /// <summary>All of the employee's additional Leave Type rows (every status), read-only.</summary>
    Task<IReadOnlyList<EmployeeExtraLeaveType>> GetExtrasAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>The employee's additional Leave Type history, oldest first (ChangedDate, then Id).</summary>
    Task<IReadOnlyList<EmployeeExtraLeaveTypeHistory>> GetExtraHistoryAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>
    /// Employees with an Active assignment to the scheme and at least one Active or Superseded additional Leave Type,
    /// with all their assignment and additional Leave Type rows (for scheme-driven reconciliation).
    /// </summary>
    Task<IReadOnlyList<EmployeeEntitlementRows>> GetSchemeEmployeesWithExtrasAsync(int schemeId, CancellationToken cancellationToken);

    Task InsertExtraAsync(EmployeeExtraLeaveType extra, CancellationToken cancellationToken);

    /// <summary>One conditional UPDATE on the row's ModifiedDate (or NULL ModifiedDate and CreatedDate); false when it no longer matches.</summary>
    Task<bool> TryUpdateExtraAsync(EmployeeExtraLeaveType updated, EmployeeExtraLeaveType expected, CancellationToken cancellationToken);

    Task AddExtraHistoryAsync(EmployeeExtraLeaveTypeHistory history, CancellationToken cancellationToken);
}

public sealed record EmployeeEntitlementRows(
    int EmployeeId,
    string EmployeeName,
    IReadOnlyList<EmployeeLeaveAssignment> Assignments,
    IReadOnlyList<EmployeeExtraLeaveType> Extras);

/// <summary>What happens to one segment of an additional Leave Type when a change is saved.</summary>
public enum ExtraImpactKind
{
    /// <summary>The segment stays Active (shown for context when its row is split).</summary>
    StaysActive = 1,

    /// <summary>The scheme provides the Leave Type for these dates: the segment becomes Superseded.</summary>
    Superseded = 2,

    /// <summary>A Superseded segment the scheme no longer provides: Reinstate or Cancel must be chosen.</summary>
    CoverageLost = 3,

    /// <summary>Chosen resolution: the additional Leave Type applies again for these dates.</summary>
    Reinstated = 4,

    /// <summary>Chosen resolution: the entitlement ends for these dates.</summary>
    Cancelled = 5,
}

/// <param name="ExtraId">The existing row (null for a row the change creates); resolutions are keyed by it.</param>
/// <param name="ProvidedBy">The scheme that provides the Leave Type, for Superseded segments.</param>
public sealed record ExtraImpactItem(
    int EmployeeId,
    string EmployeeName,
    int? ExtraId,
    int LeaveTypeId,
    string LeaveType,
    DateOnly StartDate,
    DateOnly EndDate,
    ExtraImpactKind Kind,
    string? ProvidedBy);

/// <summary>
/// Preview of the additional Leave Type rows a change would split, supersede or leave without scheme coverage.
/// <see cref="Token"/> fingerprints the planned rows (and their versions): the confirmed save recomputes the plan
/// inside its locked transaction and is refused when the fingerprint no longer matches.
/// </summary>
public sealed record ExtrasImpact(string Token, IReadOnlyList<ExtraImpactItem> Items)
{
    public bool RequiresResolution => Items.Any(item => item.Kind == ExtraImpactKind.CoverageLost);
}

/// <summary>The user's confirmation of a previewed impact.</summary>
/// <param name="Resolutions">Per lost-coverage row (by row Id): Reinstate or Cancel. Required for every such row.</param>
/// <param name="ChangeReason">Recorded on every affected row's history; required when resolutions are chosen.</param>
public sealed record ExtrasConfirmation(string? Token, IReadOnlyDictionary<int, ExtraResolution> Resolutions, string? ChangeReason)
{
    public static ExtrasConfirmation None { get; } = new(null, new Dictionary<int, ExtraResolution>(), null);

    public string? TrimmedChangeReason => string.IsNullOrWhiteSpace(ChangeReason) ? null : ChangeReason.Trim();
}
