using Platinum.Leave.Domain.Accruals;

namespace Platinum.Leave.Application.Accruals;

/// <summary>dbo.Leave_AccrualRun.Status (docs/database/18-leave-accruals.sql).</summary>
public enum AccrualRunStatus : byte
{
    Detected = 1,
    Processing = 2,
    Completed = 3,
    CompletedWithErrors = 4,
    Failed = 5,
}

/// <summary>An EMS Normal-mode payroll period whose final run has been processed (Payroll_CyclePeriodDetails.Processed = 1).</summary>
/// <param name="ProcessedDate">EMS ProcessedDate, in EMS local time; null on old periods.</param>
public sealed record PayrollFinalRun(int PeriodId, int CycleId, DateOnly PeriodStart, DateOnly PeriodEnd, DateTime? ProcessedDate);

/// <summary>EMS payroll runs, read only. Nothing in EMS is ever changed.</summary>
public interface IPayrollRunReader
{
    /// <summary>
    /// Normal-mode periods ending on or after <paramref name="periodEndFrom"/> whose final run has been processed: Processed = 1
    /// and the run recorded the employees it paid.
    /// </summary>
    Task<IReadOnlyList<PayrollFinalRun>> GetFinalRunsAsync(DateOnly periodEndFrom, CancellationToken cancellationToken);

    /// <summary>The employees paid in the period's final run (Payroll_PayrollRun_History_Employees, Normal mode).</summary>
    Task<IReadOnlyList<int>> GetPaidEmployeesAsync(int periodId, CancellationToken cancellationToken);

    /// <summary>Const_Cycle descriptions by Cycle_ID.</summary>
    Task<IReadOnlyDictionary<int, string>> GetCycleNamesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The wage units the period's final run paid (Payroll_WageTransaction rows with Processed = 1,
    /// ProcessedOnPeriodId = the period, IsApproved = 1 and Enabled = 1), summed per employee and salary head.
    /// </summary>
    Task<IReadOnlyDictionary<int, IReadOnlyDictionary<int, decimal>>> GetWorkedUnitsAsync(int periodId, CancellationToken cancellationToken);

    /// <summary>Payroll_Employee.SalaryBasedOn of the employees that have one (rate-based employees).</summary>
    Task<IReadOnlyDictionary<int, SalaryBasis>> GetSalaryBasesAsync(IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken);
}

/// <summary>A row of dbo.Leave_AccrualRun. Times are UTC except <see cref="EmsProcessedDate"/> (EMS local time).</summary>
/// <param name="StartedBy">The user who pressed Process now; null when the worker processed it.</param>
public sealed record AccrualRun(
    int Id,
    int PeriodId,
    int CycleId,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTime? EmsProcessedDate,
    AccrualRunStatus Status,
    DateTime DetectedAt,
    DateTime? StartedAt,
    int? StartedBy,
    DateTime? CompletedAt,
    int EmployeeCount,
    int PostedLineCount,
    int SkippedLineCount,
    int FailedLineCount,
    string? ErrorMessage,
    int Version);

/// <summary>A stored dbo.Leave_AccrualRunLine.</summary>
public sealed record StoredAccrualLine(int Id, int AccrualRunId, AccrualLine Line);

/// <summary>dbo.Leave_AccrualRun and dbo.Leave_AccrualRunLine, and the ledger facts the calculation needs.</summary>
public interface IAccrualRunRepository
{
    Task<IReadOnlyList<AccrualRun>> GetRunsAsync(CancellationToken cancellationToken);

    Task<AccrualRun?> GetRunAsync(int id, CancellationToken cancellationToken);

    /// <summary>Records periods not recorded yet as Detected runs; returns how many were added.</summary>
    Task<int> AddDetectedAsync(IReadOnlyList<PayrollFinalRun> runs, CancellationToken cancellationToken);

    /// <summary>Moves the run to Processing if it still has <paramref name="version"/>; false when another process got there first.</summary>
    Task<bool> TryStartAsync(int runId, int version, int? userId, DateTime now, CancellationToken cancellationToken);

    /// <summary>Sets the final status, recounts the run's lines and records the employee count.</summary>
    Task FinishAsync(int runId, AccrualRunStatus status, int employeeCount, string? errorMessage, DateTime now, CancellationToken cancellationToken);

    /// <summary>Removes Skipped and Failed lines of earlier attempts before the run is processed again (Posted and Capped lines stay).</summary>
    Task DeleteUnpostedLinesAsync(int runId, CancellationToken cancellationToken);

    Task<IReadOnlyList<StoredAccrualLine>> GetLinesAsync(int runId, CancellationToken cancellationToken);

    /// <summary>The employee's accrual keys already Posted or Capped, in any run.</summary>
    Task<IReadOnlySet<AccrualKey>> GetAccruedKeysAsync(int employeeId, CancellationToken cancellationToken);

    /// <summary>Each rule's ledger balance for the employee, counting entries dated on or before <paramref name="asOf"/>.</summary>
    Task<IReadOnlyDictionary<int, decimal>> GetRuleBalancesAsync(int employeeId, DateOnly asOf, CancellationToken cancellationToken);

    /// <summary>Stores a line and returns its Id (the ledger SourceId of a Posted line).</summary>
    Task<int> AddLineAsync(int runId, AccrualLine line, CancellationToken cancellationToken);

    Task ExecuteInTransactionAsync(Func<Task> work, CancellationToken cancellationToken);
}

/// <summary>
/// Configuration section "AccrualProcessing". While <see cref="Enabled"/> is off the background worker does nothing;
/// the Accrual Runs page can still detect, preview and process runs by hand.
/// </summary>
public sealed class AccrualProcessingOptions
{
    public const string SectionName = "AccrualProcessing";

    public bool Enabled { get; set; }

    public int IntervalMinutes { get; set; } = 5;
}
