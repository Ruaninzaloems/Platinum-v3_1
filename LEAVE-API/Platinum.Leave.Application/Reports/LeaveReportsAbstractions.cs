using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.Reports;

/// <summary>The V3 leave reports (Reports › Leave Reports, permission 3316). The Leave Register is separate (3314).</summary>
public enum LeaveReportKind
{
    /// <summary>Every leave request and adjustment captured in the range (by capture date), whatever its status now.</summary>
    CapturedTransactions = 1,

    /// <summary>Every leave request and adjustment whose leave dates fall in the range, with its approval status and approvers.</summary>
    TransactionStatus = 2,

    /// <summary>Approved leave taken in the range (the posted ledger).</summary>
    LeaveTaken = 3,

    /// <summary>Approved leave taken on Mondays in the range: one row per Monday.</summary>
    LeaveTakenOnMonday = 4,

    /// <summary>Balances per employee and Leave Type as at a date (non-zero only).</summary>
    LeaveBalance = 5,
}

/// <summary>
/// What a report covers. For <see cref="LeaveReportKind.LeaveBalance"/> only <see cref="To"/> is used (the as-at date).
/// <paramref name="Status"/> (transaction reports only): pending, approved, declined or cancelled; null = all.
/// </summary>
public sealed record LeaveReportQuery(
    LeaveReportKind Kind,
    DateOnly From,
    DateOnly To,
    string? Search = null,
    int? DepartmentId = null,
    int? DivisionId = null,
    int? CycleId = null,
    int? LeaveSchemeId = null,
    int? LeaveTypeId = null,
    string? Status = null);

/// <summary>An EMS employee as the reports show them. Department and Division are those of the current position.</summary>
public sealed record ReportEmployee(
    int Id,
    string? EmpCode,
    string FirstNames,
    string Surname,
    string Initials,
    int? DepartmentId,
    string? Department,
    int? DivisionId,
    string? Division,
    int? CycleId);

/// <summary>An Active V2 assignment (Leave Scheme or Not Entitled) of an employee.</summary>
public sealed record ReportAssignment(int EmployeeId, DateOnly StartDate, DateOnly EndDate, int? LeaveSchemeId, string? LeaveScheme);

/// <summary>One approval level of a transaction's current approval run.</summary>
/// <param name="Status">Approved, Declined, Pending, Waiting, Unresolved, Skipped or Withdrawn.</param>
/// <param name="Approver">Who acted, or (not yet acted) the positions routed to; null when not routed.</param>
public sealed record ReportApprovalLevel(int LevelNo, string Status, string? Approver);

/// <summary>A leave request or leave adjustment (never a draft).</summary>
/// <param name="IsRequest">Leave request (LR-) or leave adjustment (LA-).</param>
/// <param name="Transaction">Leave, Opening balance, Adjustment or Encashment.</param>
/// <param name="CapturedVia">Capture Leave (HR), Request Leave (Self-Service), Leave Adjustments or Bulk upload BU-{id}.</param>
/// <param name="Units">Requests: the days or hours requested. Adjustments: signed as they change the balance.</param>
/// <param name="CreatedDate">UTC.</param>
/// <param name="Levels">The levels of the current approval run, in order; empty when there is none.</param>
public sealed record ReportTransaction(
    bool IsRequest,
    int Id,
    int EmployeeId,
    int LeaveTypeId,
    string Transaction,
    string CapturedVia,
    string? ManualDocumentNumber,
    string? Reason,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal Units,
    LeaveRequestStatus Status,
    bool HasDocuments,
    DateTime CreatedDate,
    string? CreatedByName,
    IReadOnlyList<ReportApprovalLevel> Levels);

/// <summary>When transactions count: captured in a UTC window, or leave dated in a range (adjustments by effective date).</summary>
public sealed record ReportTransactionWindow(DateTime? CapturedFromUtc, DateTime? CapturedToUtc, DateOnly? LeaveFrom, DateOnly? LeaveTo);

/// <summary>Net approved leave taken on one day by one request (positive units; cancelled leave nets to nothing).</summary>
public sealed record ReportTakenDay(int RequestId, int EmployeeId, int LeaveTypeId, DateOnly Date, decimal Units);

public sealed record ReportRequestFacts(int Id, DateOnly StartDate, DateOnly EndDate, string? ManualDocumentNumber, string? Reason);

/// <summary>An employee's balance on a Leave Type (all rules) as at a date, and the units awaiting approval now.</summary>
public sealed record ReportBalance(int EmployeeId, int LeaveTypeId, decimal Balance, decimal Pending);

/// <summary>Read-only data for the leave reports.</summary>
public interface ILeaveReportsReader
{
    /// <summary>Every EMS employee (the reports filter them in memory).</summary>
    Task<IReadOnlyList<ReportEmployee>> GetEmployeesAsync(CancellationToken cancellationToken);

    /// <summary>Every Active assignment.</summary>
    Task<IReadOnlyList<ReportAssignment>> GetAssignmentsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<RegisterLeaveTypeFacts>> GetLeaveTypesAsync(CancellationToken cancellationToken);

    /// <summary>Leave requests and adjustments in the window (drafts, and drafts discarded before submission, left out).</summary>
    Task<IReadOnlyList<ReportTransaction>> GetTransactionsAsync(ReportTransactionWindow window, int? leaveTypeId, CancellationToken cancellationToken);

    /// <summary>Approved leave taken per request and day from the posted ledger, dated in the range.</summary>
    Task<IReadOnlyList<ReportTakenDay>> GetTakenAsync(DateOnly firstDate, DateOnly lastDate, int? leaveTypeId, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<int, ReportRequestFacts>> GetRequestsAsync(IReadOnlyCollection<int> requestIds, CancellationToken cancellationToken);

    /// <summary>Ledger balances per employee and Leave Type as at <paramref name="asAt"/>, with today's pending units.</summary>
    Task<IReadOnlyList<ReportBalance>> GetBalancesAsync(DateOnly asAt, int? leaveTypeId, CancellationToken cancellationToken);
}

/// <param name="Type">text, number or date (ISO yyyy-MM-dd in the rows).</param>
/// <param name="Width">Relative Excel column width.</param>
public sealed record ReportColumn(string Key, string Label, string Type, double Width);

/// <summary>A Leave Type over the whole report.</summary>
/// <param name="Units">The sum of the report's main number column (days taken, Mondays, available balance).</param>
public sealed record ReportTotal(string LeaveType, string Unit, int Rows, int Employees, decimal Units);

/// <summary>A report as a table: the same rows feed the screen, the print layout and the Excel export.</summary>
/// <param name="GeneratedAt">Local time on the server.</param>
/// <param name="Rows">Cells by column key: string, decimal, DateOnly or null.</param>
/// <param name="TotalsLabel">What <see cref="ReportTotal.Units"/> adds up, or null when the report has no totals.</param>
public sealed record LeaveReport(
    string Key,
    string Title,
    string? OrganisationName,
    DateTime GeneratedAt,
    IReadOnlyList<RegisterCriterion> Criteria,
    IReadOnlyList<string> Notes,
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    string? TotalsLabel,
    IReadOnlyList<ReportTotal> Totals);

internal static class ReportUnits
{
    public static string Name(BalanceUnit unit) => unit == BalanceUnit.Hours ? "hours" : "days";
}
