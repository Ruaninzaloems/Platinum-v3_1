using Platinum.Leave.Domain.Accruals;

namespace Platinum.Leave.Application.Accruals;

/// <summary>A row of dbo.Leave_TerminationLine (docs/database/22-leave-terminations.sql). Times are UTC.</summary>
/// <param name="CreatedBy">User_ID, or 0 when the worker made it.</param>
public sealed record StoredTermination(int Id, int EmployeeId, TerminationResult Result, DateTime CreatedAt, int CreatedBy);

/// <summary>A ledger entry with its employee and Leave Type, for termination processing.</summary>
public sealed record TerminationLedgerRow(int EmployeeId, int LeaveTypeId, TerminationLedgerEntry Entry);

/// <summary>dbo.Leave_TerminationLine, and the ledger facts termination processing needs.</summary>
public interface ITerminationRepository
{
    /// <summary>The Leave Types each of the employees has ledger entries or a current termination line in.</summary>
    Task<IReadOnlyList<(int EmployeeId, int LeaveTypeId)>> GetEmployeeLeaveTypesAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);

    /// <summary>Employees with a current termination line.</summary>
    Task<IReadOnlyList<int>> GetEmployeesWithCurrentLinesAsync(CancellationToken cancellationToken);

    /// <summary>The ledger entries of the employees.</summary>
    Task<IReadOnlyList<TerminationLedgerRow>> GetLedgerAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);

    /// <summary>The current lines of the employees.</summary>
    Task<IReadOnlyList<StoredTermination>> GetCurrentAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);

    /// <summary>Current lines with a termination date on or after <paramref name="from"/>, newest first.</summary>
    Task<IReadOnlyList<StoredTermination>> GetCurrentFromAsync(DateOnly from, CancellationToken cancellationToken);

    /// <summary>Stores a current line and returns its Id (the ledger SourceId of its entry).</summary>
    Task<int> AddAsync(int employeeId, TerminationResult result, int userId, CancellationToken cancellationToken);

    /// <summary>Marks a current line as replaced by a recalculation.</summary>
    Task SupersedeAsync(int id, int userId, CancellationToken cancellationToken);

    Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken);
}
