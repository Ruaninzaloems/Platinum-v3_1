using System.Globalization;
using Platinum.Leave.Application.Accruals;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.SchemeChanges;

/// <summary>One closing line that processing would add, replace or remove. Before is the stored line, After the recalculation.</summary>
public sealed record SchemeChangeLineChange(StoredSchemeChangeLine? Before, SchemeChangeClosing? After);

/// <summary>
/// Closes the balances of the Leave Types an employee loses through an approved scheme change (employment-change design
/// §4.3, revised): from the effective date, each ending type's balance per rule on the day before is transferred,
/// forfeited, encashed or written off (<see cref="SchemeChangeCalculator"/>), as Leave_SchemeChangeLine rows with their
/// ledger entries (SourceKind 7). Like termination it is date-driven and recalculates on every pass, because the ending
/// type's last part-month accrual (E4) arrives only when its payroll period is processed, and late leave or adjustments
/// can change the balance: a changed line is superseded, its entries reversed, and a new line posted. Lines whose ledger
/// date falls in a financial year closed for leave processing are kept, and none is added there. The background worker
/// runs a pass after the accrual runs and terminations; final approval closes a change at once when its effective date
/// has come.
/// </summary>
public sealed class SchemeChangeClosingService(
    ISchemeChangeRepository changes,
    ILeaveTypeRepository leaveTypes,
    ILeaveLedgerWriter ledger,
    IEmployeeBalanceLock balanceLock,
    FinancialYearGuard financialYear,
    TimeProvider timeProvider)
{
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    /// <summary>The worker (and "Process now"): one pass over every approved change that has taken effect.</summary>
    public async Task<CycleEndProcessResult> ProcessAsync(int? userId, CancellationToken cancellationToken)
    {
        var due = await changes.GetApprovedDueAsync(Today, cancellationToken);
        var changed = 0;
        var failures = new List<string>();
        var employees = 0;
        foreach (var change in due)
        {
            try
            {
                var count = 0;
                await changes.ExecuteInTransactionAsync<object>(async () =>
                {
                    await balanceLock.AcquireAsync(change.EmployeeId, cancellationToken);
                    count = await CloseAsync(change, userId ?? AccrualRunService.SystemUserId, cancellationToken);
                    return OperationResult.Succeeded<object>(change);
                }, cancellationToken);
                changed += count;
                employees += count > 0 ? 1 : 0;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add($"{change.DocumentNumber} (employee {change.EmployeeId.ToString(CultureInfo.InvariantCulture)}): {exception.Message}");
            }
        }

        return new CycleEndProcessResult(employees, changed, failures.Count, failures);
    }

    /// <summary>
    /// Brings the change's closing lines up to date and returns how many lines changed. Call inside a database
    /// transaction holding the employee's balance lock.
    /// </summary>
    public async Task<int> CloseAsync(SchemeChange change, int userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var lineChanges = await ChangesAsync(change, cancellationToken);
        foreach (var lineChange in lineChanges)
        {
            if (lineChange.Before is { } before)
            {
                await ledger.ReverseSourceAsync(LedgerSourceKind.SchemeChange, before.Id, userId, cancellationToken);
                await changes.SupersedeLineAsync(before.Id, userId, cancellationToken);
            }

            if (lineChange.After is { } closing)
            {
                var lineId = await changes.AddLineAsync(change.Id, change.EmployeeId, closing, userId, cancellationToken);
                await ledger.PostAsync(closing.Postings(change.EmployeeId, lineId), userId, cancellationToken);
            }
        }

        return lineChanges.Count;
    }

    /// <summary>The closing per rule of each ending type as it would be now (estimated before the effective date).</summary>
    public async Task<IReadOnlyList<SchemeChangeClosing>> EstimateAsync(
        int employeeId,
        int? changeId,
        DateOnly effectiveDate,
        IReadOnlyList<SchemeChangeDecision> decisions,
        CancellationToken cancellationToken) =>
        await CalculateAsync(employeeId, changeId, effectiveDate, decisions, today: effectiveDate > Today ? effectiveDate : Today, cancellationToken);

    /// <summary>The lines that differ from what is stored.</summary>
    public async Task<IReadOnlyList<SchemeChangeLineChange>> ChangesAsync(SchemeChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var results = await CalculateAsync(change.EmployeeId, change.Id, change.EffectiveDate, change.Decisions, Today, cancellationToken);
        var stored = (await changes.GetCurrentLinesAsync(change.Id, cancellationToken)).ToDictionary(l => l.Closing.LeaveTypeRuleId);
        var openFrom = await financialYear.EarliestOpenDateAsync(cancellationToken);
        bool Closed(SchemeChangeClosing closing) => openFrom is DateOnly open && closing.EffectiveDate < open;

        var lineChanges = new List<SchemeChangeLineChange>();
        foreach (var result in results)
        {
            var before = stored.GetValueOrDefault(result.LeaveTypeRuleId);
            if ((before is null || !before.Closing.SameAs(result)) && !Closed(result) && !(before is not null && Closed(before.Closing)))
            {
                lineChanges.Add(new(before, result));
            }
        }

        var rules = results.Select(r => r.LeaveTypeRuleId).ToHashSet();
        lineChanges.AddRange(stored.Values
            .Where(l => !rules.Contains(l.Closing.LeaveTypeRuleId) && !Closed(l.Closing))
            .Select(l => new SchemeChangeLineChange(l, null)));
        return lineChanges;
    }

    private async Task<IReadOnlyList<SchemeChangeClosing>> CalculateAsync(
        int employeeId,
        int? changeId,
        DateOnly effectiveDate,
        IReadOnlyList<SchemeChangeDecision> decisions,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var ending = decisions.Where(d => d.TypeGroup == SchemeChangeTypeGroup.Ending && d.Action is not null).ToList();
        if (ending.Count == 0)
        {
            return [];
        }

        // This change's own entries are recalculated, never read back (every line it ever posted, superseded ones too).
        var ownLines = changeId is int id ? await changes.GetAllLineIdsAsync(id, cancellationToken) : new HashSet<int>();
        var rows = await changes.GetLedgerAsync(employeeId, [.. ending.Select(d => d.LeaveTypeId)], cancellationToken);
        var entries = rows
            .Where(r => !(r.SourceKind == LedgerSourceKind.SchemeChange && ownLines.Contains(r.SourceId)))
            .ToLookup(r => r.LeaveTypeId, r => r.Entry);

        var results = new List<SchemeChangeClosing>();
        foreach (var decision in ending)
        {
            if (await leaveTypes.GetAsync(decision.LeaveTypeId, cancellationToken) is not { } type)
            {
                continue;
            }

            LeaveType? target = decision.TargetLeaveTypeId is int targetId ? await leaveTypes.GetAsync(targetId, cancellationToken) : null;
            if (decision.Action == SchemeChangeAction.Transfer && (target is null || !SchemeChangeCalculator.CanTransfer(type, target)))
            {
                throw new InvalidOperationException(
                    $"{type.Description} cannot be transferred to {target?.Description ?? "a Leave Type that no longer exists"}: the balance units differ or it has no rules.");
            }

            results.AddRange(SchemeChangeCalculator.Calculate(new SchemeChangeClosingInput(
                today, effectiveDate, type, decision.Action!.Value, target, [.. entries[type.Id]])));
        }

        return results;
    }
}
