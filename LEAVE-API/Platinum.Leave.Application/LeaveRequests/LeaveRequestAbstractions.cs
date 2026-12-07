using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.LeaveRequests;

/// <summary>dbo.Leave_Request with its days and history.</summary>
public interface ILeaveRequestRepository
{
    /// <summary>The request with its days, as stored (read-only); null when it does not exist.</summary>
    Task<LeaveRequest?> GetAsync(int id, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveRequestSummary>> SearchAsync(LeaveRequestSearch search, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveRequestHistory>> GetHistoryAsync(int leaveRequestId, CancellationToken cancellationToken);

    /// <summary>
    /// The employees' leave per date in the inclusive range: active request days only (draft, awaiting approval,
    /// approved, cancellation requested), with the request's status and Leave Type. Optionally only some statuses.
    /// </summary>
    Task<IReadOnlyList<CalendarLeaveDay>> GetLeaveDaysAsync(
        IReadOnlyCollection<int> employeeIds,
        DateOnly firstDate,
        DateOnly lastDate,
        IReadOnlyCollection<LeaveRequestStatus>? statuses,
        CancellationToken cancellationToken);

    /// <summary>Dates in the range already taken by another active request of the employee (with that request's Id).</summary>
    Task<IReadOnlyList<(int LeaveRequestId, DateOnly Date)>> FindOverlapsAsync(
        int employeeId, DateOnly firstDate, DateOnly lastDate, int? excludingRequestId, CancellationToken cancellationToken);

    /// <summary>
    /// The employee's live requests of the Leave Type (draft, awaiting approval, approved or awaiting cancellation)
    /// starting within the inclusive range, other than <paramref name="excludingRequestId"/>. Declined and cancelled
    /// requests are not occurrences.
    /// </summary>
    Task<int> CountOccurrencesAsync(int employeeId, int leaveTypeId, DateOnly firstDate, DateOnly lastDate, int? excludingRequestId, CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="work"/> in one transaction, committing only when it succeeds.</summary>
    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    /// <summary>
    /// Inserts the request and its days and assigns the Id. Throws
    /// <see cref="Abstractions.UniqueConstraintViolationException"/> when a date is already taken by other leave.
    /// </summary>
    Task InsertAsync(LeaveRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Saves <paramref name="updated"/> only while the row still has <paramref name="expected"/>'s version. False when
    /// another change got there first. When the days changed (an edit) they replace the stored ones, and their day
    /// allocations go with them (the caller writes new ones). When only the status changed, the stored days are kept and
    /// only their active flag follows, so the allocations (pending reservations) survive Submit, Approve, Decline and
    /// Cancel. Throws <see cref="Abstractions.UniqueConstraintViolationException"/> when a date is already taken.
    /// </summary>
    Task<bool> TryUpdateAsync(LeaveRequest updated, LeaveRequest expected, CancellationToken cancellationToken);

    /// <summary>Replaces the request's day allocations (the pending reservation per date and deduction priority rule).</summary>
    Task ReplaceAllocationsAsync(int leaveRequestId, IReadOnlyList<DayAllocation> allocations, CancellationToken cancellationToken);

    /// <summary>The request's stored day allocations, by date then rule.</summary>
    Task<IReadOnlyList<DayAllocation>> GetAllocationsAsync(int leaveRequestId, CancellationToken cancellationToken);

    Task AddHistoryAsync(LeaveRequestHistory history, CancellationToken cancellationToken);
}

/// <summary>One date of a leave request as a calendar shows it.</summary>
public sealed record CalendarLeaveDay(
    int EmployeeId,
    DateOnly Date,
    int LeaveRequestId,
    LeaveRequestStatus Status,
    int LeaveTypeId,
    string LeaveType,
    string? LeaveTypeColor,
    Domain.Configuration.LeaveTypes.BalanceUnit BalanceUnit,
    decimal Portion,
    decimal ChargedUnits,
    Domain.LeaveDays.DayExclusion Exclusion);

/// <param name="EmployeeIds">When set, only these employees (e.g. a manager's team); combined with <paramref name="EmployeeId"/>.</param>
public sealed record LeaveRequestSearch(
    int? EmployeeId,
    IReadOnlyCollection<LeaveRequestStatus>? Statuses,
    DateOnly? From,
    DateOnly? To,
    IReadOnlyCollection<int>? EmployeeIds = null);

public sealed record LeaveRequestSummary(
    int Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    int LeaveTypeId,
    string LeaveType,
    string? LeaveTypeColor,
    LeaveRequestSource Source,
    LeaveRequestStatus Status,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal TotalUnits,
    Domain.Configuration.LeaveTypes.BalanceUnit BalanceUnit,
    string? ManualDocumentNumber,
    int CreatedBy,
    DateTime CreatedDate,
    int? UploadBatchId = null);

/// <summary>
/// One balance (Leave Type rule = deduction priority) of an employee: ledger totals by kind and the units held by
/// submitted requests that are not decided yet. Every amount is signed as in the ledger (taken is negative).
/// <para>
/// Availability is judged by the leave date (accrual design A2): a credit (opening balance, accrual, positive
/// adjustment, carry forward) serves leave dated on or after its own date, while every debit (taken, pending, negative
/// adjustment, encashment) and every reversal counts whatever its date. Cycle-end forfeits and expiries (and their
/// reversals) are the exception: they count from their own date, like credits, so leave dated in an old cycle can
/// still use the balance its cycle end forfeits, and carried units serve leave until they expire.
/// <see cref="LaterCredits"/> are those dated entries after <see cref="AsOf"/> (a forfeit is negative); they are in
/// <see cref="Balance"/> but not yet in <see cref="Available"/>.
/// </para>
/// </summary>
public sealed record RuleBalance(
    int LeaveTypeRuleId,
    int DeductionPriority,
    string Description,
    DateOnly RuleStartDate,
    DateOnly RuleEndDate,
    decimal Opening,
    decimal Accrued,
    decimal CarriedForward,
    decimal Adjusted,
    decimal Taken,
    decimal Forfeited,
    decimal Encashed,
    decimal Pending,
    DateOnly AsOf,
    IReadOnlyList<DatedCredit> LaterCredits)
{
    /// <summary>Everything posted to the ledger, including approved future leave (V3: prevents overbooking).</summary>
    public decimal Balance => Opening + Accrued + CarriedForward + Adjusted + Taken + Forfeited + Encashed;

    /// <summary>Credits already posted but dated after <see cref="AsOf"/>: not usable for leave before their dates.</summary>
    public decimal NotYetUsable => LaterCredits.Sum(credit => credit.Units);

    /// <summary>V3 Available Balance on <see cref="AsOf"/>: the balance less pending leave and less credits dated later.</summary>
    public decimal Available => Balance - Pending - NotYetUsable;

    /// <summary>What is available on <paramref name="date"/> (on or after <see cref="AsOf"/>).</summary>
    public decimal AvailableOn(DateOnly date)
    {
        if (date < AsOf)
        {
            throw new ArgumentOutOfRangeException(nameof(date), "The balance was read as at a later date.");
        }

        return Available + LaterCredits.Where(credit => credit.Date <= date).Sum(credit => credit.Units);
    }
}

/// <summary>Balances from dbo.Leave_Ledger and pending allocations; only accruals already posted count.</summary>
public interface ILeaveBalanceReader
{
    /// <summary>
    /// Every rule of the Leave Type, in deduction order, with the employee's balance in it as at
    /// <paramref name="asOf"/> (see <see cref="RuleBalance"/>). Pending is what submitted (undecided) transactions hold:
    /// leave requests' day allocations, and negative adjustments and encashments. Positive adjustments and opening
    /// balances count only once approved and posted. The transaction being edited or submitted
    /// (<paramref name="excludingRequestId"/> or <paramref name="excludingAdjustmentId"/>) is left out: it does not
    /// compete with itself.
    /// </summary>
    Task<IReadOnlyList<RuleBalance>> GetAsync(int employeeId, int leaveTypeId, DateOnly asOf, int? excludingRequestId, int? excludingAdjustmentId, CancellationToken cancellationToken);
}

/// <summary>User_UserDetail.EmpID: the employee a Platinum user is (Self-Service).</summary>
public interface IUserEmployeeLink
{
    /// <summary>The Payroll_Employee.Employee_ID linked to the user, or null when the user is not an employee.</summary>
    Task<int?> GetEmployeeIdAsync(int userId, CancellationToken cancellationToken);
}
