using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Application.Reports;

/// <summary>
/// What the Leave Register covers. <paramref name="Search"/> matches the employee number, name or ID; the other filters
/// are optional (null = all). Department and Division are those of the employee's current position, Cycle is the
/// employee's payroll cycle, and Leave Scheme matches employees on that scheme at any time in the range.
/// </summary>
public sealed record LeaveRegisterQuery(
    DateOnly From,
    DateOnly To,
    string? Search = null,
    int? DepartmentId = null,
    int? DivisionId = null,
    int? CycleId = null,
    int? LeaveSchemeId = null,
    int? LeaveTypeId = null);

public sealed record RegisterOption(int Id, string Name);

/// <param name="OrganisationName">AAAA_ConfigSettings MuniName, printed at the top of the register.</param>
public sealed record LeaveRegisterFilters(
    IReadOnlyList<OrganisationUnit> Departments,
    IReadOnlyList<OrganisationUnit> Divisions,
    IReadOnlyList<RegisterOption> Cycles,
    IReadOnlyList<RegisterOption> LeaveSchemes,
    IReadOnlyList<RegisterOption> LeaveTypes,
    string? OrganisationName);

/// <param name="LeaveScheme">The scheme on the last day of the range the employee was employed ("Not entitled" or null when none).</param>
public sealed record RegisterEmployeeFacts(
    int Id,
    string? EmpCode,
    string Name,
    DateOnly? JoiningDate,
    DateOnly? EndDate,
    string? Department,
    string? Division,
    string? Cycle,
    string? LeaveScheme);

public sealed record RegisterLeaveTypeFacts(int Id, string Description, BalanceUnit Unit);

public sealed record RegisterRuleFacts(int Id, int LeaveTypeId, int DeductionPriority, string Description);

/// <summary>An employee's balance on one rule at the close of the day before the register starts.</summary>
public sealed record RegisterBroughtForward(int EmployeeId, int LeaveTypeRuleId, decimal Units);

/// <summary>A Leave_Ledger row dated inside the register range.</summary>
/// <param name="IsReversal">The row reverses an earlier row (a cancellation or a recalculation).</param>
/// <param name="PostedAt">UTC.</param>
public sealed record RegisterEntry(
    long Id,
    int EmployeeId,
    int LeaveTypeId,
    int LeaveTypeRuleId,
    LedgerEntryType EntryType,
    DateOnly EffectiveDate,
    decimal Units,
    LedgerSourceKind SourceKind,
    int? SourceId,
    bool IsReversal,
    DateTime PostedAt);

/// <param name="CreatedDate">UTC.</param>
public sealed record RegisterDocumentFacts(int Id, string? ManualDocumentNumber, string? Reason, DateTime CreatedDate);

public sealed record RegisterLedger(
    IReadOnlyList<RegisterLeaveTypeFacts> LeaveTypes,
    IReadOnlyList<RegisterRuleFacts> Rules,
    IReadOnlyList<RegisterBroughtForward> BroughtForward,
    IReadOnlyList<RegisterEntry> Entries,
    IReadOnlyDictionary<int, RegisterDocumentFacts> Requests,
    IReadOnlyDictionary<int, RegisterDocumentFacts> Adjustments);

/// <summary>Read-only data for the Leave Register: EMS employees and organisation, and the V2 ledger.</summary>
public interface ILeaveRegisterReader
{
    Task<LeaveRegisterFilters> GetFiltersAsync(CancellationToken cancellationToken);

    /// <summary>Employees employed on any day of the range who match the query's employee filters, ordered by employee number.</summary>
    Task<IReadOnlyList<RegisterEmployeeFacts>> GetEmployeesAsync(LeaveRegisterQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// The ledger of <paramref name="employeeIds"/> (optionally one Leave Type): balances brought forward to
    /// the first date and every entry dated in the range, with the
    /// documents they came from (<paramref name="firstDate"/> to <paramref name="lastDate"/>).
    /// </summary>
    Task<RegisterLedger> GetLedgerAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly firstDate,
        DateOnly lastDate,
        int? leaveTypeId,
        CancellationToken cancellationToken);
}
