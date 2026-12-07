using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Domain.Accruals;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Application.Accruals;

/// <summary>One termination line that processing would add, replace or remove. Before is the current stored line, After the recalculation.</summary>
public sealed record TerminationChange(int EmployeeId, int LeaveTypeId, StoredTermination? Before, TerminationResult? After);

/// <summary>A termination line with the employee's number and name and the Leave Type and rule names.</summary>
/// <param name="Result">What is (or would be) posted; for a removal, the line being reversed.</param>
/// <param name="Removed">Processing would reverse the line and post nothing (the end date was cleared or the balance is now zero).</param>
public sealed record TerminationView(
    int? Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    string? LeaveType,
    string? Rule,
    BalanceUnit? BalanceUnit,
    TerminationResult Result,
    TerminationResult? Before,
    bool Removed,
    DateTime? CreatedAt);

/// <summary>
/// Termination processing (accrual design §6e): for each employee terminated in EMS (Payroll_Employee.EndDate), closes
/// every rule's balance the day after the last day employed: encashed (Encash on Termination), forfeited, or, when
/// negative, written off (see <see cref="TerminationCalculator"/>). Date-driven: the background worker runs a pass
/// after the accrual runs, so the last part-month's accrual is in the balance, and the Accrual Runs page can preview
/// and run one by hand.
/// <list type="bullet">
/// <item>Every pass recalculates and changes only what differs: the current line is superseded and its entry reversed,
/// and a new line is posted. Late leave, a late accrual, or an end date EMS corrects or clears (reinstatement) is
/// corrected on the next pass.</item>
/// <item>Each employee is posted in their own transaction under the employee balance lock.</item>
/// <item>Lines whose ledger date falls in a financial year closed for leave processing are kept, and none is added there.</item>
/// </list>
/// </summary>
public sealed class TerminationService(
    ITerminationRepository terminations,
    IEmployeeLeaveDataReader employees,
    ILeaveTypeRepository leaveTypes,
    ILeaveSetupRepository setup,
    ILeaveProcessingModeReader processingMode,
    ILeaveLedgerWriter ledger,
    IEmployeeBalanceLock balanceLock,
    FinancialYearGuard financialYear,
    TimeProvider timeProvider)
{
    /// <summary>How far back the Terminations list goes.</summary>
    public const int ListMonths = 18;

    /// <summary>The changes a pass would make now. Nothing is written.</summary>
    public async Task<OperationResult<IReadOnlyList<TerminationView>>> PreviewAsync(CancellationToken cancellationToken)
    {
        if (await ReadinessProblemAsync(cancellationToken) is { } problem)
        {
            return OperationResult.Invalid<IReadOnlyList<TerminationView>>(string.Empty, problem);
        }

        var context = await LoadContextAsync(cancellationToken);
        var data = await employees.LoadAsync(cancellationToken);
        var changes = await ChangesAsync(context, data, await CandidatesAsync(context, data, cancellationToken), cancellationToken);
        return OperationResult.Succeeded(Views(
            changes.Select(c => (c.Before?.Id, c.EmployeeId, c.LeaveTypeId, c.After ?? c.Before!.Result, c.Before?.Result, c.After is null, (DateTime?)null)),
            data,
            context));
    }

    /// <summary>"Process now" (and the worker): one pass. <paramref name="userId"/> null means the worker.</summary>
    public async Task<OperationResult<CycleEndProcessResult>> ProcessAsync(int? userId, CancellationToken cancellationToken)
    {
        if (await ReadinessProblemAsync(cancellationToken) is { } problem)
        {
            return OperationResult.Invalid<CycleEndProcessResult>(string.Empty, problem);
        }

        var context = await LoadContextAsync(cancellationToken);
        var data = await employees.LoadAsync(cancellationToken);
        var changedEmployees = (await ChangesAsync(context, data, await CandidatesAsync(context, data, cancellationToken), cancellationToken))
            .Select(c => c.EmployeeId).Distinct().Order().ToList();
        var changed = 0;
        var failures = new List<string>();
        foreach (var employeeId in changedEmployees)
        {
            try
            {
                await terminations.ExecuteInTransactionAsync(async () =>
                {
                    await balanceLock.AcquireAsync(employeeId, cancellationToken);

                    // Recalculated under the lock: leave may have been posted since the pass started.
                    foreach (var change in await ChangesAsync(context, data, [employeeId], cancellationToken))
                    {
                        await ApplyAsync(change, userId ?? AccrualRunService.SystemUserId, cancellationToken);
                        changed++;
                    }
                }, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var person = data.Employees.FirstOrDefault(e => e.Id == employeeId);
                failures.Add($"{person?.EmpCode ?? Number(employeeId)} {person?.FullName}: {exception.Message}".Trim());
            }
        }

        return OperationResult.Succeeded(new CycleEndProcessResult(changedEmployees.Count, changed, failures.Count, failures));
    }

    /// <summary>Current termination lines of the last <see cref="ListMonths"/> months, newest first.</summary>
    public async Task<IReadOnlyList<TerminationView>> ListAsync(CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(cancellationToken);
        var lines = await terminations.GetCurrentFromAsync(context.Today.AddMonths(-ListMonths), cancellationToken);
        foreach (var typeId in lines.Select(l => l.Result.LeaveTypeId).Distinct())
        {
            await context.LeaveTypeAsync(typeId, cancellationToken);
        }

        var data = await employees.LoadAsync(cancellationToken);
        return [.. Views(lines.Select(l => ((int?)l.Id, l.EmployeeId, l.Result.LeaveTypeId, l.Result, (TerminationResult?)null, false, (DateTime?)l.CreatedAt)), data, context)
            .OrderByDescending(v => v.Result.TerminationDate)];
    }

    // ---- calculation --------------------------------------------------------------------------------------------

    /// <summary>Employees terminated for leave purposes today, and employees with a current line (perhaps reinstated since).</summary>
    private async Task<IReadOnlyList<int>> CandidatesAsync(Context context, EmployeeLeaveData data, CancellationToken cancellationToken)
    {
        var terminated = data.Employees
            .Where(e => TerminationCalculator.TerminationDate(e.EndDate, context.LeaveStart, context.Today) is not null)
            .Select(e => e.Id);
        return [.. terminated.Concat(await terminations.GetEmployeesWithCurrentLinesAsync(cancellationToken)).Distinct().Order()];
    }

    /// <summary>The termination lines that differ from what is stored, for the employees.</summary>
    private async Task<IReadOnlyList<TerminationChange>> ChangesAsync(Context context, EmployeeLeaveData data, IReadOnlyCollection<int> employeeIds, CancellationToken cancellationToken)
    {
        if (employeeIds.Count == 0)
        {
            return [];
        }

        var pairs = await terminations.GetEmployeeLeaveTypesAsync(employeeIds, cancellationToken);
        var entries = (await terminations.GetLedgerAsync(employeeIds, cancellationToken)).ToLookup(r => (r.EmployeeId, r.LeaveTypeId), r => r.Entry);
        var stored = (await terminations.GetCurrentAsync(employeeIds, cancellationToken)).ToLookup(l => (l.EmployeeId, l.Result.LeaveTypeId));
        var people = data.Employees.ToDictionary(e => e.Id);
        bool Closed(TerminationResult result) => result.EntryDate < context.OpenFrom;

        var changes = new List<TerminationChange>();
        foreach (var (employeeId, typeId) in pairs.OrderBy(p => p.EmployeeId).ThenBy(p => p.LeaveTypeId))
        {
            if (await context.LeaveTypeAsync(typeId, cancellationToken) is not { } type)
            {
                continue;
            }

            var results = TerminationCalculator.Calculate(new TerminationInput(
                context.Today, context.LeaveStart, people.GetValueOrDefault(employeeId)?.EndDate, type, [.. entries[(employeeId, typeId)]]));
            var current = stored[(employeeId, typeId)].ToDictionary(l => l.Result.LeaveTypeRuleId);
            foreach (var result in results)
            {
                var before = current.GetValueOrDefault(result.LeaveTypeRuleId);
                if ((before is null || !before.Result.SameAs(result)) && !Closed(result) && !(before is not null && Closed(before.Result)))
                {
                    changes.Add(new TerminationChange(employeeId, typeId, before, result));
                }
            }

            // Lines that no longer apply (end date cleared or changed, balance now zero), unless in a closed year.
            var rules = results.Select(r => r.LeaveTypeRuleId).ToHashSet();
            changes.AddRange(current.Values
                .Where(l => !rules.Contains(l.Result.LeaveTypeRuleId) && !Closed(l.Result))
                .Select(l => new TerminationChange(employeeId, typeId, l, null)));
        }

        return changes;
    }

    private async Task ApplyAsync(TerminationChange change, int userId, CancellationToken cancellationToken)
    {
        if (change.Before is { } before)
        {
            await ledger.ReverseSourceAsync(LedgerSourceKind.Termination, before.Id, userId, cancellationToken);
            await terminations.SupersedeAsync(before.Id, userId, cancellationToken);
        }

        if (change.After is not { } result)
        {
            return;
        }

        var lineId = await terminations.AddAsync(change.EmployeeId, result, userId, cancellationToken);
        await ledger.PostAsync(
            [new LedgerPosting(change.EmployeeId, result.LeaveTypeId, result.LeaveTypeRuleId, result.EntryType, result.EntryDate,
                result.PostedUnits, LedgerSourceKind.Termination, lineId, result.TerminationDate)],
            userId,
            cancellationToken);
    }

    private static IReadOnlyList<TerminationView> Views(
        IEnumerable<(int? Id, int EmployeeId, int LeaveTypeId, TerminationResult Result, TerminationResult? Before, bool Removed, DateTime? CreatedAt)> lines,
        EmployeeLeaveData data,
        Context context)
    {
        var people = data.Employees.ToDictionary(e => e.Id);
        return [.. lines
            .Select(l =>
            {
                var person = people.GetValueOrDefault(l.EmployeeId);
                var type = context.CachedLeaveType(l.LeaveTypeId);
                return new TerminationView(l.Id, l.EmployeeId, person?.EmpCode, person?.FullName ?? $"Employee {Number(l.EmployeeId)}", type?.Description,
                    type?.Rules.FirstOrDefault(r => r.Id == l.Result.LeaveTypeRuleId)?.Description, type?.BalanceUnit, l.Result, l.Before, l.Removed, l.CreatedAt);
            })
            .OrderBy(v => v.EmployeeName, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.EmployeeId).ThenBy(v => v.LeaveType).ThenBy(v => v.Rule)];
    }

    // ---- context and checks -------------------------------------------------------------------------------------

    private async Task<Context> LoadContextAsync(CancellationToken cancellationToken) => new(
        DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime),
        (await setup.GetAsync(cancellationToken))?.LeaveStartDate ?? DateOnly.MaxValue,
        await financialYear.EarliestOpenDateAsync(cancellationToken),
        leaveTypes);

    private async Task<string?> ReadinessProblemAsync(CancellationToken cancellationToken)
    {
        var leaveSetup = await setup.GetAsync(cancellationToken);
        if (leaveSetup is not { EnableLeave: true, LeaveStartDate: DateOnly })
        {
            return "Leave is not enabled in Leave Setup, or it has no Leave Start Date, so no terminations can be processed.";
        }

        return (await processingMode.GetAsync(cancellationToken)).IsV2
            ? null
            : "Leave is still processed in legacy EMS, so V2 terminations cannot be processed.";
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed record Context(DateOnly Today, DateOnly LeaveStart, DateOnly? OpenFrom, ILeaveTypeRepository LeaveTypes)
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

        public LeaveType? CachedLeaveType(int id) => types.GetValueOrDefault(id);
    }
}
