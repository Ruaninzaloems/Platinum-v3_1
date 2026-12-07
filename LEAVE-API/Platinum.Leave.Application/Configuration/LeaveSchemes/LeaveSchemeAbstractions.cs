using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Application.Configuration.LeaveSchemes;

public interface ILeaveSchemeRepository
{
    Task<IReadOnlyList<LeaveSchemeSummary>> SearchAsync(string? search, DateOnly today, CancellationToken cancellationToken);

    /// <summary>The scheme with all its links, tracked for changes; null when it does not exist.</summary>
    Task<LeaveScheme?> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>True when another scheme (current or ended) already uses <paramref name="description"/> (case-insensitive).</summary>
    Task<bool> DescriptionExistsAsync(string description, int? excludingId, CancellationToken cancellationToken);

    /// <summary>Every Leave Type with its rules (read-only), for the selector, summaries and validity checks.</summary>
    Task<IReadOnlyList<LeaveType>> GetLeaveTypesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveSchemeHistory>> GetHistoryAsync(int leaveSchemeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveSchemeLeaveTypeHistory>> GetLinkHistoryAsync(int leaveSchemeId, CancellationToken cancellationToken);

    void Add(LeaveScheme scheme);

    void AddHistory(LeaveSchemeHistory history);

    void AddLinkHistory(LeaveSchemeLeaveTypeHistory history);

    /// <summary>Persists tracked changes; throws ConcurrencyConflictException / UniqueConstraintViolationException.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken);
}

/// <summary>
/// Whether employees reference a scheme link (assignments, balances or transactions). Those V2 tables are designed in
/// the employee phase; until then no implementation can answer "yes", so this is NOT yet a protection.
/// </summary>
public interface ILeaveSchemeUsage
{
    /// <summary>False when the check cannot be performed yet; see <see cref="IsAvailable"/>.</summary>
    Task<bool> LinkIsReferencedAsync(int linkId, CancellationToken cancellationToken);

    /// <summary>True once employee assignment, balance and transaction tables exist and are checked.</summary>
    bool IsAvailable { get; }
}

/// <summary>Scheme links that use a Leave Type, so shortening the Leave Type's dates can be validated.</summary>
public interface ILeaveTypeSchemeLinks
{
    Task<IReadOnlyList<LeaveTypeSchemeLink>> GetLinksAsync(int leaveTypeId, CancellationToken cancellationToken);
}

public sealed record LeaveTypeSchemeLink(int LeaveSchemeId, string SchemeDescription, DateOnly StartDate, DateOnly EndDate);

/// <summary>Reads dbo.Payroll_ConditionOfService (an existing EMS table).</summary>
public interface IConditionOfServiceLookup
{
    Task<IReadOnlyList<ConditionOfServiceItem>> GetAllAsync(CancellationToken cancellationToken);
}

/// <param name="Code">ConditionShortDesc, e.g. "SALGBC".</param>
/// <param name="Description">ConditionDesc, e.g. "Bargaining Council Agreement".</param>
public sealed record ConditionOfServiceItem(int Id, string Code, string Description, bool Enabled, DateOnly StartDate, DateOnly EndDate)
{
    public string Name => $"{Code} – {Description}";
}

public sealed record LeaveSchemeSummary(
    int Id,
    string Description,
    int ConditionOfServiceId,
    DateOnly StartDate,
    DateOnly EndDate,
    int CurrentLeaveTypeCount,
    int LinkCount);

/// <summary>
/// Employee assignments to a scheme, so scheme changes cannot strand them: the scheme may not be shortened below any
/// Active assignment (U4), and its Condition of Service may not change while current or future assignments exist.
/// </summary>
public interface ILeaveSchemeAssignments
{
    Task<IReadOnlyList<FieldError>> ConflictsAsync(
        int schemeId,
        DateOnly newStartDate,
        DateOnly newEndDate,
        int previousConditionOfServiceId,
        int newConditionOfServiceId,
        DateOnly today,
        CancellationToken cancellationToken);
}
