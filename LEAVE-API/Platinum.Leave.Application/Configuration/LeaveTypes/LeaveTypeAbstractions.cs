using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Application.Configuration.LeaveTypes;

public interface ILeaveTypeRepository
{
    Task<IReadOnlyList<LeaveTypeSummary>> SearchAsync(string? search, CancellationToken cancellationToken);

    /// <summary>The Leave Type with all its rules, tracked for changes; null when it does not exist.</summary>
    Task<LeaveType?> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>True when another Leave Type already uses <paramref name="description"/> (case-insensitive).</summary>
    Task<bool> DescriptionExistsAsync(string description, int? excludingId, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveTypeHistory>> GetHistoryAsync(int leaveTypeId, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveTypeRuleHistory>> GetRuleHistoryAsync(int leaveTypeId, CancellationToken cancellationToken);

    void Add(LeaveType leaveType);

    void AddHistory(LeaveTypeHistory history);

    void AddRuleHistory(LeaveTypeRuleHistory history);

    /// <summary>
    /// Persists tracked changes. Throws <see cref="Abstractions.ConcurrencyConflictException"/> when a row changed
    /// since it was read and <see cref="Abstractions.UniqueConstraintViolationException"/> for duplicate keys.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="work"/> in one database transaction: everything it saves commits together or not at all.</summary>
    Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken);
}

/// <summary>Reference data the Leave Type page selects from.</summary>
public interface ILeaveTypeLookups
{
    /// <summary>Const_LeaveClassification_sys rows.</summary>
    Task<IReadOnlyList<LookupItem>> GetLeaveClassificationsAsync(CancellationToken cancellationToken);

    /// <summary>Const_Gender rows.</summary>
    Task<IReadOnlyList<LookupItem>> GetGendersAsync(CancellationToken cancellationToken);

    /// <summary>
    /// EMS earnings salary heads (Payroll_SalaryHead with an IRP5 code of TransactionTypeID 1, the heads EMS wage
    /// capture offers), for "Salary heads counted as worked". Enabled when both the head and its IRP5 code are.
    /// </summary>
    Task<IReadOnlyList<LookupItem>> GetSalaryHeadsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Whether employee balances or leave transactions reference a Leave Type or rule. V2 balance and transaction tables
/// are designed in the engine phase; until then implementations report "not in use".
/// </summary>
/// <summary>
/// Employees' additional Leave Types that use a Leave Type: a Leave Type change may not leave an Active one outside
/// the new dates or limited to another gender. Checked inside the save's transaction under the entitlement lock.
/// </summary>
public interface ILeaveTypeExtras
{
    Task<IReadOnlyList<Domain.Configuration.FieldError>> ConflictsAsync(
        int leaveTypeId,
        DateOnly startDate,
        DateOnly endDate,
        int? applicableGenderId,
        CancellationToken cancellationToken);
}

public interface ILeaveTypeUsage
{
    Task<bool> LeaveTypeHasBalancesOrTransactionsAsync(int leaveTypeId, CancellationToken cancellationToken);

    Task<bool> RuleHasBalancesOrTransactionsAsync(int ruleId, CancellationToken cancellationToken);
}

/// <param name="Color">Leave Classifications only: the calendar colour as stored in EMS (display only).</param>
/// <param name="Abbreviation">Leave Classifications only: the calendar abbreviation (display only).</param>
public sealed record LookupItem(int Id, string Name, bool Enabled, string? Color = null, string? Abbreviation = null);

public sealed record LeaveTypeSummary(
    int Id,
    string Description,
    int LeaveClassificationId,
    string? LeaveClassification,
    LeaveBaseType LeaveBaseType,
    BalanceUnit BalanceUnit,
    DateOnly StartDate,
    DateOnly EndDate,
    int RuleCount);
