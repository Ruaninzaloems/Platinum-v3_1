using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveDays;
using Platinum.Leave.Domain.Accruals;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Application.Accruals;

/// <summary>A run with its EMS cycle name, for the Accrual Runs page.</summary>
/// <param name="CanProcess">Not processing, not completed, and every earlier run of the cycle is completed.</param>
/// <param name="WaitingFor">Why it cannot be processed yet, when it cannot.</param>
public sealed record AccrualRunSummary(AccrualRun Run, string CycleName, bool CanProcess, string? WaitingFor);

/// <summary>A line with the employee's number and name.</summary>
public sealed record AccrualLineView(int? Id, string? EmpCode, string EmployeeName, string? LeaveType, AccrualLine Line);

public sealed record AccrualRunDetail(AccrualRunSummary Summary, IReadOnlyList<AccrualLineView> Lines);

/// <summary>The result of Detect: how many new final runs were recorded.</summary>
public sealed record AccrualDetection(int Added);

/// <summary>What Preview would post now, without writing anything.</summary>
public sealed record AccrualPreview(AccrualRunSummary Summary, int EmployeeCount, IReadOnlyList<AccrualLineView> Lines);

/// <summary>
/// Accrual runs (accrual design §3): an EMS final run (Normal mode, Processed = 1) of a pay period ending on or after
/// the Leave Start Date becomes a run; processing it posts Accrual entries to the ledger for the employees paid in it,
/// dated at the period end. The background worker and the Accrual Runs page use the same code.
/// <list type="bullet">
/// <item>Runs of one payroll cycle are processed in period-end order; cycles are independent.</item>
/// <item>A run is claimed by moving it to Processing with its Version, so two API instances never process it together.
/// A run left in Processing for <see cref="StaleProcessingMinutes"/> minutes (a crash) may be claimed again.</item>
/// <item>Each employee is posted in their own transaction under the employee balance lock. A failure is stored as a
/// Failed line and the run ends "Completed with errors"; processing it again retries only what is missing, because
/// a Posted or Capped accrual key is never accrued twice (unique index).</item>
/// </list>
/// </summary>
public sealed class AccrualRunService(
    IPayrollRunReader payroll,
    IAccrualRunRepository runs,
    IEmployeeLeaveDataReader employees,
    ILeaveTypeRepository leaveTypes,
    ILeaveSetupRepository setup,
    ILeaveProcessingModeReader processingMode,
    ILeaveLedgerWriter ledger,
    IEmployeeBalanceLock balanceLock,
    FinancialYearGuard financialYear,
    IWorkScheduleReader schedules,
    TimeProvider timeProvider)
{
    /// <summary>Leave_Ledger.PostedBy of entries posted by the background worker (no user).</summary>
    public const int SystemUserId = 0;

    public const int StaleProcessingMinutes = 30;

    public async Task<IReadOnlyList<AccrualRunSummary>> ListAsync(CancellationToken cancellationToken)
    {
        var all = await runs.GetRunsAsync(cancellationToken);
        var summarise = await SummariserAsync(all, cancellationToken);
        return [.. all.OrderByDescending(r => r.PeriodEnd).ThenBy(r => r.CycleId).Select(summarise)];
    }

    public async Task<OperationResult<AccrualRunDetail>> GetAsync(int id, CancellationToken cancellationToken)
    {
        var all = await runs.GetRunsAsync(cancellationToken);
        if (all.FirstOrDefault(r => r.Id == id) is not { } run)
        {
            return OperationResult.NotFound<AccrualRunDetail>(NotFoundMessage(id));
        }

        var lines = await runs.GetLinesAsync(id, cancellationToken);
        var data = await employees.LoadAsync(cancellationToken);
        var views = await ViewsAsync(lines.Select(l => (l.Id as int?, l.Line)), data, cancellationToken);
        return OperationResult.Succeeded(new AccrualRunDetail((await SummariserAsync(all, cancellationToken))(run), views));
    }

    /// <summary>Records every final run not recorded yet. Returns how many were added, or why nothing can be detected.</summary>
    public async Task<OperationResult<AccrualDetection>> DetectAsync(CancellationToken cancellationToken)
    {
        if (await ReadinessProblemAsync(cancellationToken) is { } problem)
        {
            return OperationResult.Invalid<AccrualDetection>(string.Empty, problem.Message);
        }

        var finalRuns = await payroll.GetFinalRunsAsync((await LeaveStartAsync(cancellationToken))!.Value, cancellationToken);
        return OperationResult.Succeeded(new AccrualDetection(await runs.AddDetectedAsync(finalRuns, cancellationToken)));
    }

    /// <summary>Works out what processing the run would post now, for every employee paid in it. Nothing is written.</summary>
    public async Task<OperationResult<AccrualPreview>> PreviewAsync(int id, CancellationToken cancellationToken)
    {
        var all = await runs.GetRunsAsync(cancellationToken);
        if (all.FirstOrDefault(r => r.Id == id) is not { } run)
        {
            return OperationResult.NotFound<AccrualPreview>(NotFoundMessage(id));
        }

        if (await ReadinessProblemAsync(cancellationToken) is { } problem)
        {
            return OperationResult.Invalid<AccrualPreview>(string.Empty, problem.Message);
        }

        var context = await LoadContextAsync(run, cancellationToken);
        var lines = new List<AccrualLine>();
        foreach (var employeeId in context.Paid)
        {
            lines.AddRange(await CalculateAsync(context, employeeId, cancellationToken));
        }

        var views = await ViewsAsync(lines.Select(l => ((int?)null, l)), context.Data, cancellationToken);
        return OperationResult.Succeeded(new AccrualPreview((await SummariserAsync(all, cancellationToken))(run), context.Paid.Count, views));
    }

    /// <summary>"Process now" (and the worker): processes one run. <paramref name="userId"/> null means the worker.</summary>
    public async Task<OperationResult<AccrualRunSummary>> ProcessAsync(int id, int version, int? userId, CancellationToken cancellationToken)
    {
        var all = await runs.GetRunsAsync(cancellationToken);
        if (all.FirstOrDefault(r => r.Id == id) is not { } run)
        {
            return OperationResult.NotFound<AccrualRunSummary>(NotFoundMessage(id));
        }

        var summary = (await SummariserAsync(all, cancellationToken))(run);
        if (!summary.CanProcess)
        {
            return OperationResult.Conflict<AccrualRunSummary>(summary.WaitingFor ?? "This run cannot be processed now.");
        }

        if (run.Version != version)
        {
            return OperationResult.Conflict<AccrualRunSummary>(ChangedMessage);
        }

        if (await ReadinessProblemAsync(cancellationToken) is { } problem)
        {
            return OperationResult.Invalid<AccrualRunSummary>(string.Empty, problem.Message);
        }

        if (!await runs.TryStartAsync(id, version, userId, Now(), cancellationToken))
        {
            return OperationResult.Conflict<AccrualRunSummary>(ChangedMessage);
        }

        var employeeCount = 0;
        try
        {
            await runs.DeleteUnpostedLinesAsync(id, cancellationToken);
            var context = await LoadContextAsync(run, cancellationToken);
            employeeCount = context.Paid.Count;
            var failed = false;
            foreach (var employeeId in context.Paid)
            {
                failed |= !await PostEmployeeAsync(context, id, employeeId, userId ?? SystemUserId, cancellationToken);
            }

            await runs.FinishAsync(id, failed ? AccrualRunStatus.CompletedWithErrors : AccrualRunStatus.Completed, employeeCount, null, Now(), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await runs.FinishAsync(id, AccrualRunStatus.Failed, employeeCount, Truncate(exception.Message, 2000), Now(), CancellationToken.None);
        }

        var finished = (await runs.GetRunAsync(id, cancellationToken))!;
        return OperationResult.Succeeded((await SummariserAsync(await runs.GetRunsAsync(cancellationToken), cancellationToken))(finished));
    }

    /// <summary>
    /// The worker's pass: detect new final runs, then process every run that is due, cycle by cycle in period-end
    /// order. Runs in a closed financial year are passed over; a cycle stops at a run that fails. Returns how many
    /// runs were processed.
    /// </summary>
    public async Task<int> ProcessDueAsync(CancellationToken cancellationToken)
    {
        if ((await DetectAsync(cancellationToken)).Status != OperationStatus.Succeeded)
        {
            return 0;
        }

        var processed = 0;
        var openFrom = await financialYear.EarliestOpenDateAsync(cancellationToken);
        var all = await runs.GetRunsAsync(cancellationToken);
        foreach (var cycle in all.GroupBy(r => r.CycleId))
        {
            foreach (var run in cycle
                         .Where(r => r.Status is AccrualRunStatus.Detected or AccrualRunStatus.Processing && !(r.PeriodEnd < openFrom))
                         .OrderBy(r => r.PeriodEnd))
            {
                var result = await ProcessAsync(run.Id, run.Version, null, cancellationToken);
                if (result.Status != OperationStatus.Succeeded || result.Value!.Run.Status == AccrualRunStatus.Failed)
                {
                    break;
                }

                processed++;
            }
        }

        return processed;
    }

    // ---- processing ---------------------------------------------------------------------------------------------

    private async Task<bool> PostEmployeeAsync(RunContext context, int runId, int employeeId, int userId, CancellationToken cancellationToken)
    {
        try
        {
            await runs.ExecuteInTransactionAsync(async () =>
            {
                await balanceLock.AcquireAsync(employeeId, cancellationToken);
                foreach (var line in await CalculateAsync(context, employeeId, cancellationToken))
                {
                    var lineId = await runs.AddLineAsync(runId, line, cancellationToken);
                    if (line.Outcome == AccrualOutcome.Posted)
                    {
                        await ledger.PostAsync(
                            [new LedgerPosting(employeeId, line.LeaveTypeId!.Value, line.LeaveTypeRuleId!.Value, LedgerEntryType.Accrual,
                                line.EffectiveDate!.Value, line.PostedUnits!.Value, LedgerSourceKind.AccrualRun, lineId, line.KeyDate, line.CycleStartDate)],
                            userId,
                            cancellationToken);
                    }
                }
            }, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await runs.AddLineAsync(runId, new AccrualLine(employeeId, null, null, null, null, null, null, AccrualOutcome.Failed,
                AccrualSkipReason.Failed, Truncate($"Not posted: {exception.Message}", 500)), CancellationToken.None);
            return false;
        }
    }

    private async Task<IReadOnlyList<AccrualLine>> CalculateAsync(RunContext context, int employeeId, CancellationToken cancellationToken)
    {
        if (!context.Employees.TryGetValue(employeeId, out var employee))
        {
            return [new AccrualLine(employeeId, null, null, null, null, null, null, AccrualOutcome.Skipped, AccrualSkipReason.NotEmployed,
                "The employee was not found in Payroll_Employee.")];
        }

        var entitlement = LeaveEntitlement.Periods(
            context.Data.Assignments.Where(a => a.EmployeeId == employeeId),
            context.Data.Extras.Where(e => e.EmployeeId == employeeId),
            context.Schemes);
        var types = new Dictionary<int, LeaveType>();
        foreach (var typeId in entitlement.Select(p => p.LeaveTypeId).Distinct())
        {
            if (await context.LeaveTypeAsync(typeId, cancellationToken) is { } type)
            {
                types[typeId] = type;
            }
        }

        return AccrualCalculator.Calculate(new AccrualInput(
            new AccrualPeriod(context.Run.PeriodStart, context.Run.PeriodEnd),
            context.LeaveStart,
            new AccrualEmployee(employeeId, employee.JoiningDate, employee.EndDate, employee.GenderId,
                context.SalaryBases.TryGetValue(employeeId, out var basis) ? basis : null),
            entitlement,
            types,
            await runs.GetRuleBalancesAsync(employeeId, context.Run.PeriodEnd, cancellationToken),
            await runs.GetAccruedKeysAsync(employeeId, cancellationToken),
            await WorkedAsync(context, employeeId, cancellationToken),
            context.Data.CycleStartDatesFor(employeeId)));
    }

    /// <summary>
    /// The wage units the run paid the employee, with their scheduled hours per working day in the pay period (shift
    /// rotation, as leave capture uses) for converting days and hours (C3). Schedules are read only for employees the
    /// run paid wage units to.
    /// </summary>
    private async Task<WorkedUnits?> WorkedAsync(RunContext context, int employeeId, CancellationToken cancellationToken)
    {
        if (!context.Worked.TryGetValue(employeeId, out var units))
        {
            return null;
        }

        var data = await schedules.LoadAsync(employeeId, cancellationToken);
        if (data is null)
        {
            return new WorkedUnits(units, null, "the employee was not found");
        }

        var schedule = WorkScheduleResolver.Resolve(data.Employee, data.Rotation, data.Shifts, context.Run.PeriodStart, context.Run.PeriodEnd);
        if (schedule.Error is { } error)
        {
            return new WorkedUnits(units, null, error.Message);
        }

        var working = schedule.Days.Where(day => day.IsWorkingDay).ToList();
        return working.Count == 0
            ? new WorkedUnits(units, null, "no working days are scheduled in the period")
            : new WorkedUnits(units, Math.Round(working.Sum(day => day.ScheduledHours) / working.Count, 4, MidpointRounding.AwayFromZero));
    }

    private async Task<RunContext> LoadContextAsync(AccrualRun run, CancellationToken cancellationToken)
    {
        var data = await employees.LoadAsync(cancellationToken);
        var paid = (await payroll.GetPaidEmployeesAsync(run.PeriodId, cancellationToken)).Distinct().Order().ToList();
        var leaveStart = (await LeaveStartAsync(cancellationToken))!.Value;
        var worked = await payroll.GetWorkedUnitsAsync(run.PeriodId, cancellationToken);
        var bases = await payroll.GetSalaryBasesAsync(paid, cancellationToken);
        return new RunContext(run, leaveStart, data, paid, data.Employees.ToDictionary(e => e.Id), data.Schemes.ToDictionary(s => s.Id), leaveTypes, worked, bases);
    }

    // ---- views and checks -------------------------------------------------------------------------------------

    /// <summary>Loads what summarising needs once (cycle names, the financial year cut-off) and returns the summariser.</summary>
    private async Task<Func<AccrualRun, AccrualRunSummary>> SummariserAsync(IReadOnlyList<AccrualRun> all, CancellationToken cancellationToken)
    {
        var names = await payroll.GetCycleNamesAsync(cancellationToken);
        var openFrom = await financialYear.EarliestOpenDateAsync(cancellationToken);
        var now = Now();
        return run => Summarise(run, all, names, openFrom, now);
    }

    /// <summary>
    /// Whether the run can be processed now. Accruals are dated at the period end, so a run whose period ends before
    /// <paramref name="openFrom"/> (the prior financial year lock, Leave Setup) can no longer be processed, like any
    /// other leave transaction. Such a run does not hold up the later runs of its cycle: it can never be processed.
    /// </summary>
    private static AccrualRunSummary Summarise(AccrualRun run, IReadOnlyList<AccrualRun> all, IReadOnlyDictionary<int, string> cycleNames, DateOnly? openFrom, DateTime now)
    {
        var cycleName = cycleNames.GetValueOrDefault(run.CycleId) ?? $"Cycle {Number(run.CycleId)}";
        bool Closed(AccrualRun r) => openFrom is DateOnly open && r.PeriodEnd < open;

        string? waiting = null;
        if (run.Status is AccrualRunStatus.Completed)
        {
            waiting = "This run is completed.";
        }
        else if (run.Status is AccrualRunStatus.Processing && run.StartedAt is DateTime started && started > now.AddMinutes(-StaleProcessingMinutes))
        {
            waiting = "This run is being processed.";
        }
        else if (Closed(run))
        {
            waiting = $"The period ends before {Date(openFrom!.Value)}, in a financial year that is closed for leave processing, so its accruals can no longer be posted. Correct balances with leave adjustments if needed.";
        }
        else if (all.Where(r => r.CycleId == run.CycleId && r.PeriodEnd < run.PeriodEnd && !Closed(r)
                         && r.Status is not (AccrualRunStatus.Completed or AccrualRunStatus.CompletedWithErrors))
                     .OrderBy(r => r.PeriodEnd).FirstOrDefault() is { } earlier)
        {
            waiting = $"Process the {cycleName} run for the period ending {Date(earlier.PeriodEnd)} first.";
        }

        return new AccrualRunSummary(run, cycleName, waiting is null, waiting);
    }

    private async Task<IReadOnlyList<AccrualLineView>> ViewsAsync(IEnumerable<(int? Id, AccrualLine Line)> lines, EmployeeLeaveData data, CancellationToken cancellationToken)
    {
        var people = data.Employees.ToDictionary(e => e.Id);
        var typeNames = new Dictionary<int, string?>();
        var views = new List<AccrualLineView>();
        foreach (var (id, line) in lines)
        {
            string? typeName = null;
            if (line.LeaveTypeId is int typeId)
            {
                if (!typeNames.TryGetValue(typeId, out typeName))
                {
                    typeName = (await leaveTypes.GetAsync(typeId, cancellationToken))?.Description;
                    typeNames[typeId] = typeName;
                }
            }

            var person = people.GetValueOrDefault(line.EmployeeId);
            views.Add(new AccrualLineView(id, person?.EmpCode, person?.FullName ?? $"Employee {Number(line.EmployeeId)}", typeName, line));
        }

        return [.. views.OrderBy(v => v.EmployeeName, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Line.EmployeeId).ThenBy(v => v.LeaveType).ThenBy(v => v.Line.KeyDate)];
    }

    private async Task<Readiness?> ReadinessProblemAsync(CancellationToken cancellationToken)
    {
        var leaveSetup = await setup.GetAsync(cancellationToken);
        if (leaveSetup is not { EnableLeave: true, LeaveStartDate: DateOnly })
        {
            return new Readiness("Leave is not enabled in Leave Setup, or it has no Leave Start Date, so no accruals can be processed.");
        }

        return (await processingMode.GetAsync(cancellationToken)).IsV2
            ? null
            : new Readiness("Leave is still processed in legacy EMS, so V2 accruals cannot be processed.");
    }

    private async Task<DateOnly?> LeaveStartAsync(CancellationToken cancellationToken) => (await setup.GetAsync(cancellationToken))?.LeaveStartDate;

    private DateTime Now()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    private static string NotFoundMessage(int id) => $"Accrual run {Number(id)} was not found.";

    private const string ChangedMessage = "This accrual run was changed or started by someone else. Reload the page and try again.";

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed record Readiness(string Message);

    private sealed record RunContext(
        AccrualRun Run,
        DateOnly LeaveStart,
        EmployeeLeaveData Data,
        IReadOnlyList<int> Paid,
        IReadOnlyDictionary<int, EmployeeRecord> Employees,
        IReadOnlyDictionary<int, SchemeFacts> Schemes,
        ILeaveTypeRepository LeaveTypes,
        IReadOnlyDictionary<int, IReadOnlyDictionary<int, decimal>> Worked,
        IReadOnlyDictionary<int, SalaryBasis> SalaryBases)
    {
        private readonly Dictionary<int, LeaveType?> types = [];

        public async Task<LeaveType?> LeaveTypeAsync(int id, CancellationToken cancellationToken)
        {
            if (!types.TryGetValue(id, out var type))
            {
                type = await LeaveTypes.GetAsync(id, cancellationToken);
                types[id] = type;
            }

            return type;
        }
    }
}
