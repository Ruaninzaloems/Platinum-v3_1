using Platinum.Leave.Domain.Accruals;

namespace Platinum.Leave.Application.Accruals;

/// <summary>A row of dbo.Leave_CycleEndLine (docs/database/21-leave-cycle-ends.sql). Times are UTC.</summary>
/// <param name="CreatedBy">User_ID, or 0 when the worker made it.</param>
public sealed record StoredCycleEnd(
    int Id,
    int EmployeeId,
    CycleEndResult Result,
    bool IsCurrent,
    DateTime CreatedAt,
    int CreatedBy,
    DateTime? SupersededAt);

/// <summary>A ledger entry with its employee and Leave Type, for cycle-end processing.</summary>
public sealed record CycleEndLedgerRow(int EmployeeId, int LeaveTypeId, CycleEndLedgerEntry Entry);

/// <summary>dbo.Leave_CycleEndLine, and the ledger facts cycle-end processing needs.</summary>
public interface ICycleEndRepository
{
    /// <summary>Every (employee, Leave Type) with ledger entries or a current cycle-end line.</summary>
    Task<IReadOnlyList<(int EmployeeId, int LeaveTypeId)>> GetEmployeeLeaveTypesAsync(CancellationToken cancellationToken);

    /// <summary>The ledger entries of the employees (null: everyone) in the Leave Types.</summary>
    Task<IReadOnlyList<CycleEndLedgerRow>> GetLedgerAsync(IReadOnlyCollection<int>? employeeIds, IReadOnlyCollection<int> leaveTypeIds, CancellationToken cancellationToken);

    /// <summary>The current lines of the employees (null: everyone).</summary>
    Task<IReadOnlyList<StoredCycleEnd>> GetCurrentAsync(IReadOnlyCollection<int>? employeeIds, CancellationToken cancellationToken);

    /// <summary>Current lines for cycles ending on or after <paramref name="from"/>, newest cycle end first.</summary>
    Task<IReadOnlyList<StoredCycleEnd>> GetCurrentEndingFromAsync(DateOnly from, CancellationToken cancellationToken);

    /// <summary>Stores a current line and returns its Id (the ledger SourceId of its entries).</summary>
    Task<int> AddAsync(int employeeId, CycleEndResult result, int userId, CancellationToken cancellationToken);

    /// <summary>Marks a current line as replaced by a recalculation.</summary>
    Task SupersedeAsync(int id, int userId, CancellationToken cancellationToken);

    Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken);
}
