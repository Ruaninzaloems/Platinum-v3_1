using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.SchemeChanges;

/// <summary>A row of dbo.Leave_SchemeChangeLine. Times are UTC.</summary>
/// <param name="CreatedBy">User_ID, or 0 when the worker made it.</param>
public sealed record StoredSchemeChangeLine(int Id, int SchemeChangeId, int EmployeeId, SchemeChangeClosing Closing, DateTime CreatedAt, int CreatedBy);

/// <summary>A ledger entry of an employee's Leave Type with its source, for scheme change closing.</summary>
public sealed record SchemeChangeLedgerRow(int LeaveTypeId, LedgerSourceKind SourceKind, int SourceId, SchemeChangeLedgerEntry Entry);

/// <summary>A transaction on an ending type dated on or after the effective date: it blocks submission and approval (§4.1).</summary>
public sealed record BlockingTransaction(string DocumentNumber, int LeaveTypeId, DateOnly StartDate, DateOnly EndDate, LeaveRequestStatus Status);

/// <summary>A scheme change in a list.</summary>
public sealed record SchemeChangeSummary(
    int Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    AssignmentType ToAssignmentType,
    int? ToLeaveSchemeId,
    string? ToScheme,
    int? FromLeaveSchemeId,
    string? FromScheme,
    DateOnly EffectiveDate,
    LeaveRequestStatus Status,
    int CreatedBy,
    DateTime CreatedDate);

/// <summary>dbo.Leave_SchemeChange, its decisions, history and closing lines (docs/database/25-leave-scheme-changes.sql).</summary>
public interface ISchemeChangeRepository
{
    /// <summary>The change with its decisions (read-only); null when it does not exist.</summary>
    Task<SchemeChange?> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>The employee's Draft or Submitted change, if any (there is at most one).</summary>
    Task<SchemeChange?> GetOpenAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>Changes newest first; of one employee, or of every employee when <paramref name="employeeId"/> is null.</summary>
    Task<IReadOnlyList<SchemeChangeSummary>> SearchAsync(int? employeeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SchemeChangeHistory>> GetHistoryAsync(int schemeChangeId, CancellationToken cancellationToken);

    /// <summary>Inserts the change and its decisions and assigns the Id; throws UniqueConstraintViolationException for a second open change.</summary>
    Task InsertAsync(SchemeChange change, CancellationToken cancellationToken);

    /// <summary>Saves <paramref name="updated"/> (and replaces its decisions) only while the row still has <paramref name="expected"/>'s version.</summary>
    Task<bool> TryUpdateAsync(SchemeChange updated, SchemeChange expected, CancellationToken cancellationToken);

    Task AddHistoryAsync(SchemeChangeHistory history, CancellationToken cancellationToken);

    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    // ---- facts the checks need ---------------------------------------------------------------------------------------

    /// <summary>The last day of the latest completed accrual run period that has a line for the employee (E1), or null.</summary>
    Task<DateOnly?> GetLastAccruedPeriodEndAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>Lodged leave requests and adjustments (Submitted, Approved, Cancellation requested) of the Leave Types dated on or after <paramref name="from"/>.</summary>
    Task<IReadOnlyList<BlockingTransaction>> GetTransactionsFromAsync(int employeeId, IReadOnlyCollection<int> leaveTypeIds, DateOnly from, CancellationToken cancellationToken);

    /// <summary>The employee's ledger entries of the Leave Types.</summary>
    Task<IReadOnlyList<SchemeChangeLedgerRow>> GetLedgerAsync(int employeeId, IReadOnlyCollection<int> leaveTypeIds, CancellationToken cancellationToken);

    // ---- closing lines ---------------------------------------------------------------------------------------------

    /// <summary>The employee's approved changes with their decisions, oldest first.</summary>
    Task<IReadOnlyList<SchemeChange>> GetApprovedAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>Approved changes whose effective date is on or before <paramref name="today"/>, oldest first.</summary>
    Task<IReadOnlyList<SchemeChange>> GetApprovedDueAsync(DateOnly today, CancellationToken cancellationToken);

    /// <summary>The current closing lines of the change.</summary>
    Task<IReadOnlyList<StoredSchemeChangeLine>> GetCurrentLinesAsync(int schemeChangeId, CancellationToken cancellationToken);

    /// <summary>The Ids of every line the change ever had, superseded ones too (the SourceIds of its ledger entries).</summary>
    Task<IReadOnlySet<int>> GetAllLineIdsAsync(int schemeChangeId, CancellationToken cancellationToken);

    /// <summary>Stores a current line and returns its Id (the ledger SourceId of its entries).</summary>
    Task<int> AddLineAsync(int schemeChangeId, int employeeId, SchemeChangeClosing closing, int userId, CancellationToken cancellationToken);

    /// <summary>Marks a current line as replaced by a recalculation.</summary>
    Task SupersedeLineAsync(int id, int userId, CancellationToken cancellationToken);
}

/// <summary>
/// A Leave Type the change affects, with what it means for the employee: an ending type's balance per rule as at the
/// day before the effective date (an estimate until the change is posted and its payroll period processed) and the
/// action; a new type's cycle start date.
/// </summary>
public sealed record SchemeChangeTypeView(
    int LeaveTypeId,
    string LeaveType,
    BalanceUnit BalanceUnit,
    SchemeChangeTypeGroup Group,
    SchemeChangeAction? Action,
    int? TargetLeaveTypeId,
    string? TargetLeaveType,
    DateOnly? CycleStartDate,
    bool UsesCycleStartDate,
    IReadOnlyList<SchemeChangeRuleBalance> Balances,
    IReadOnlyList<int> TransferTargets);

/// <summary>One rule of an ending type: the balance to close and what the closing posts.</summary>
public sealed record SchemeChangeRuleBalance(int LeaveTypeRuleId, string Rule, decimal Balance, SchemeChangeOutcome? Outcome, bool Posted);

/// <summary>The impact of a scheme change (§4.2), recalculated whenever it is shown.</summary>
/// <param name="Estimated">The balances may still change: not posted yet, or the payroll period of the change not processed.</param>
public sealed record SchemeChangeImpact(
    int EmployeeId,
    int? FromAssignmentId,
    AssignmentType? FromAssignmentType,
    int? FromLeaveSchemeId,
    string? FromScheme,
    DateOnly? FromStartDate,
    IReadOnlyList<SchemeChangeTypeView> Types,
    IReadOnlyList<BlockingTransaction> BlockingTransactions,
    IReadOnlyList<Domain.Configuration.FieldError> Errors,
    bool Estimated);

/// <summary>A scheme change with names, its impact and what the user may do.</summary>
public sealed record SchemeChangeDetail(
    SchemeChange Change,
    string? EmpCode,
    string EmployeeName,
    string? ToScheme,
    SchemeChangeImpact Impact,
    string? CreatedByName,
    bool MayEdit,
    bool MaySubmit,
    bool MayCancel);
