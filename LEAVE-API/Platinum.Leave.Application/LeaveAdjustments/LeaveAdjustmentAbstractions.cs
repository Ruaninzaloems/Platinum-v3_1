using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Application.LeaveAdjustments;

/// <summary>
/// Appends to dbo.Leave_Ledger, which is append-only (a trigger refuses updates and deletes). Corrections are reversal
/// rows that point to the entry they reverse.
/// </summary>
public interface ILeaveLedgerWriter
{
    Task PostAsync(IReadOnlyList<LedgerPosting> postings, int userId, CancellationToken cancellationToken);

    /// <summary>Reverses every not-yet-reversed entry of the source; returns how many were reversed.</summary>
    Task<int> ReverseSourceAsync(LedgerSourceKind sourceKind, int sourceId, int userId, CancellationToken cancellationToken);
}

/// <summary>dbo.Leave_Adjustment with its history.</summary>
public interface ILeaveAdjustmentRepository
{
    /// <summary>The adjustment as stored (read-only); null when it does not exist.</summary>
    Task<LeaveAdjustment?> GetAsync(int id, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveAdjustmentSummary>> SearchAsync(int? employeeId, CancellationToken cancellationToken);

    /// <summary>The adjustments of these employees only (newest first).</summary>
    Task<IReadOnlyList<LeaveAdjustmentSummary>> SearchAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveAdjustmentHistory>> GetHistoryAsync(int leaveAdjustmentId, CancellationToken cancellationToken);

    /// <summary>A live (draft, submitted, approved, cancellation requested) Opening Balance of the employee in the rule.</summary>
    Task<LeaveAdjustment?> FindLiveOpeningBalanceAsync(int employeeId, int leaveTypeRuleId, int? excludingId, CancellationToken cancellationToken);

    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    /// <summary>Inserts and assigns the Id; throws UniqueConstraintViolationException for a second live Opening Balance.</summary>
    Task InsertAsync(LeaveAdjustment adjustment, CancellationToken cancellationToken);

    /// <summary>Saves <paramref name="updated"/> only while the row still has <paramref name="expected"/>'s version.</summary>
    Task<bool> TryUpdateAsync(LeaveAdjustment updated, LeaveAdjustment expected, CancellationToken cancellationToken);

    Task AddHistoryAsync(LeaveAdjustmentHistory history, CancellationToken cancellationToken);
}

public sealed record LeaveAdjustmentSummary(
    int Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    int LeaveTypeId,
    string LeaveType,
    string? LeaveTypeColor,
    string Rule,
    LeaveAdjustmentType AdjustmentType,
    decimal Units,
    Domain.Configuration.LeaveTypes.BalanceUnit BalanceUnit,
    DateOnly EffectiveDate,
    LeaveRequestStatus Status,
    string? ManualDocumentNumber,
    DateTime CreatedDate,
    int? UploadBatchId = null);
