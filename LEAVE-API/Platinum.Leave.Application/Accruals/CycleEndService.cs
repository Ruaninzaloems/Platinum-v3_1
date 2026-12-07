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

/// <summary>One cycle end that processing would add, replace or remove. Before is the current stored line, After the recalculation.</summary>
public sealed record CycleEndChange(int EmployeeId, int LeaveTypeId, StoredCycleEnd? Before, CycleEndResult? After);

/// <summary>A cycle end with the employee's number and name and the Leave Type and rule names.</summary>
public sealed record CycleEndView(
    int? Id,
    int EmployeeId,
    string? EmpCode,
    string EmployeeName,
    string? LeaveType,
    string? Rule,
    CycleEndResult Result,
    CycleEndResult? Before,
    DateTime? CreatedAt);

/// <summary>
/// Leave the employee will lose on <paramref name="ForfeitDate"/> unless they take it first: the unused balance at a
/// cycle end, or (<paramref name="IsExpiry"/>) carried units reaching their expiry date.
/// </summary>
public sealed record ForfeitWarning(int LeaveTypeId, string LeaveType, BalanceUnit BalanceUnit, decimal Units, DateOnly ForfeitDate, bool IsExpiry);

/// <summary>What a pass did: the cycle ends added or replaced, removed, and employees that failed.</summary>
public sealed record CycleEndProcessResult(int Employees, int Changed, int Failed, IReadOnlyList<string> Failures);

/// <summary>
/// Cycle-end processing (accrual design §5, B7): closes every leave cycle that has ended for rules that forfeit unused
/// leave, posting the forfeit and the carried units' expiry (see <see cref="CycleEndCalculator"/>). Date-driven, not
/// tied to payroll: the background worker runs a pass before it processes accrual runs, and the Accrual Runs page can
/// preview and run one by hand.
/// <list type="bullet">
/// <item>Every pass recalculates every cycle end from the leave itself and changes only what differs: the current line
/// is superseded and its ledger entries reversed, and a new line is posted. So leave captured late for an old cycle,
/// a late accrual or a cancellation corrects the forfeit on the next pass.</item>
/// <item>Each employee whose cycle ends change is posted in their own transaction under the employee balance lock;
/// one employee's failure does not stop the others.</item>
/// <item>Lines whose forfeit falls in a financial year closed for leave processing are kept as they are.</item>
/// </list>
/// </summary>
public sealed class CycleEndService(
    ICycleEndRepository cycleEnds,
    IEmployeeLeaveDataReader employees,
    ILeaveTypeRepository leaveTypes,
    ILeaveSetupRepository setup,
    ILeaveProcessingModeReader processingMode,
    ILeaveLedgerWriter ledger,
    IEmployeeBalanceLock balanceLock,
    FinancialYearGuard financialYear,
    TimeProvider timeProvider)
{
    /// <summary>How far back the Cycle Ends list goes.</summary>
    public const int ListMonths = 18;

    /// <summary>The changes a pass would make now. Nothing is written.</summary>
    public async Task<OperationResult<IReadOnlyList<CycleEndView>>> PreviewAsync(CancellationToken cancellationToken)
    {
        if (await ReadinessProblemAsync(cancellationToken) is { } problem)
        {
            return OperationResult.Invalid<IReadOnlyList<CycleEndView>>(string.Empty, problem);
        }

        var context = await LoadContextAsync(cancellationToken);
        var data = await employees.LoadAsync(cancellationToken);
        var changes = await ChangesAsync(context, data, null, cancellationToken);
        return OperationResult.Succeeded(Views(changes.Select(c => (c.Before?.Id, c.EmployeeId, c.LeaveTypeId, c.After ?? Removed(c.Before!.Result), c.Before?.Result, (DateTime?)null)), data, context));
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
        var changedEmployees = (await ChangesAsync(context, data, null, cancellationToken)).Select(c => c.EmployeeId).Distinct().Order().ToList();
        var changed = 0;
        var failures = new List<string>();
        foreach (var employeeId in changedEmployees)
        {
            try
            {
                await cycleEnds.ExecuteInTransactionAsync(async () =>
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

    /// <summary>Current cycle ends of the last <see cref="ListMonths"/> months, newest first.</summary>
    public async Task<IReadOnlyList<CycleEndView>> ListAsync(CancellationToken cancellationToken)
    {
        var context = await LoadContextAsync(cancellationToken);
        var lines = await cycleEnds.GetCurrentEndingFromAsync(context.Today.AddMonths(-ListMonths), cancellationToken);
        foreach (var typeId in lines.Select(l => l.Result.LeaveTypeId).Distinct())
        {
            await context.LeaveTypeAsync(typeId, cancellationToken);
        }

        var data = await employees.LoadAsync(cancellationToken);
        return [.. Views(lines.Select(l => ((int?)l.Id, l.EmployeeId, l.Result.LeaveTypeId, l.Result, (CycleEndResult?)null, (DateTime?)l.CreatedAt)), data, context)
            .OrderByDescending(v => v.Result.CycleEndDate)];
    }

    /// <summary>
    /// The dashboard's forfeit notification: what the employee will lose within Leave Setup's "Notification Forfeit
    /// Leave" days unless they take it first. That covers cycles ending in that window (as if no more leave is taken)
    /// and carried units expiring in it. Empty when the setting is blank or leave is not processed in V2.
    /// </summary>
    public async Task<IReadOnlyList<ForfeitWarning>> GetUpcomingForfeitsAsync(int employeeId, CancellationToken cancellationToken)
    {
        if (await setup.GetAsync(cancellationToken) is not { NotificationForfeitLeaveDays: > 0 and var days }
            || await ReadinessProblemAsync(cancellationToken) is not null)
        {
            return [];
        }

        var context = await LoadContextAsync(cancellationToken);
        var horizon = context.Today.AddDays(days);
        var personData = await employees.LoadForEmployeeAsync(employeeId, cancellationToken);
        var person = personData.Employees.FirstOrDefault(e => e.Id == employeeId);
        var cycleStarts = personData.CycleStartDatesFor(employeeId);
        if (person is null)
        {
            return [];
        }

        var typeIds = new List<int>();
        foreach (var (_, typeId) in (await cycleEnds.GetEmployeeLeaveTypesAsync(cancellationToken)).Where(p => p.EmployeeId == employeeId))
        {
            if (await context.LeaveTypeAsync(typeId, cancellationToken) is { } type && type.Rules.Any(r => r.ForfeitUnusedLeave))
            {
                typeIds.Add(typeId);
            }
        }

        if (typeIds.Count == 0)
        {
            return [];
        }

        var entries = (await cycleEnds.GetLedgerAsync([employeeId], typeIds, cancellationToken)).ToLookup(r => r.LeaveTypeId, r => r.Entry);
        var stored = (await cycleEnds.GetCurrentAsync([employeeId], cancellationToken)).ToLookup(l => l.Result.LeaveTypeId, l => l.Result);
        var warnings = new List<ForfeitWarning>();
        foreach (var typeId in typeIds)
        {
            var type = (await context.LeaveTypeAsync(typeId, cancellationToken))!;

            // Closed as if today were the day after the window, so cycles ending within it are included.
            var results = CycleEndCalculator.Calculate(new CycleEndInput(
                horizon.AddDays(1), context.LeaveStart, context.OpenFrom, person.JoiningDate, person.EndDate, type, [.. entries[typeId]], [.. stored[typeId]],
                cycleStarts.GetValueOrDefault(typeId)));
            foreach (var result in results)
            {
                if (result.CycleEndDate >= context.Today && result.Forfeited > 0m)
                {
                    warnings.Add(new ForfeitWarning(type.Id, type.Description, type.BalanceUnit, result.Forfeited, result.ForfeitDate, IsExpiry: false));
                }

                if (result.ExpiryDate is DateOnly expiry && expiry >= context.Today && expiry <= horizon && result.Expired > 0m)
                {
                    warnings.Add(new ForfeitWarning(type.Id, type.Description, type.BalanceUnit, result.Expired, result.ExpiryForfeitDate!.Value, IsExpiry: true));
                }
            }
        }

        return [.. warnings
            .GroupBy(w => (w.LeaveTypeId, w.ForfeitDate, w.IsExpiry))
            .Select(g => g.First() with { Units = g.Sum(w => w.Units) })
            .OrderBy(w => w.ForfeitDate).ThenBy(w => w.LeaveType)];
    }

    // ---- calculation --------------------------------------------------------------------------------------------

    /// <summary>The cycle ends that differ from what is stored, for the employees (null: everyone).</summary>
    private async Task<IReadOnlyList<CycleEndChange>> ChangesAsync(Context context, EmployeeLeaveData data, IReadOnlyCollection<int>? employeeIds, CancellationToken cancellationToken)
    {
        var pairs = (await cycleEnds.GetEmployeeLeaveTypesAsync(cancellationToken))
            .Where(p => employeeIds is null || employeeIds.Contains(p.EmployeeId))
            .ToList();
        var stored = (await cycleEnds.GetCurrentAsync(employeeIds, cancellationToken))
            .ToLookup(l => (l.EmployeeId, l.Result.LeaveTypeId));

        // Only Leave Types with a rule that forfeits, or with cycle ends already stored, need closing.
        var typeIds = new List<int>();
        foreach (var typeId in pairs.Select(p => p.LeaveTypeId).Distinct().Order())
        {
            if (await context.LeaveTypeAsync(typeId, cancellationToken) is { } type
                && (type.Rules.Any(r => r.ForfeitUnusedLeave) || pairs.Any(p => p.LeaveTypeId == typeId && stored[(p.EmployeeId, typeId)].Any())))
            {
                typeIds.Add(typeId);
            }
        }

        if (typeIds.Count == 0)
        {
            return [];
        }

        var entries = (await cycleEnds.GetLedgerAsync(employeeIds, typeIds, cancellationToken)).ToLookup(r => (r.EmployeeId, r.LeaveTypeId), r => r.Entry);
        var people = data.Employees.ToDictionary(e => e.Id);
        var changes = new List<CycleEndChange>();
        foreach (var (employeeId, typeId) in pairs.Where(p => typeIds.Contains(p.LeaveTypeId)).OrderBy(p => p.EmployeeId).ThenBy(p => p.LeaveTypeId))
        {
            var type = (await context.LeaveTypeAsync(typeId, cancellationToken))!;
            var person = people.GetValueOrDefault(employeeId);
            var current = stored[(employeeId, typeId)].ToList();
            var results = CycleEndCalculator.Calculate(new CycleEndInput(
                context.Today,
                context.LeaveStart,
                context.OpenFrom,
                person?.JoiningDate,
                person?.EndDate,
                type,
                [.. entries[(employeeId, typeId)]],
                [.. current.Select(l => l.Result)],
                data.CycleStartDatesFor(employeeId).GetValueOrDefault(typeId)));

            var byKey = current.ToDictionary(l => (l.Result.LeaveTypeRuleId, l.Result.CycleEndDate));
            foreach (var result in results)
            {
                var before = byKey.GetValueOrDefault((result.LeaveTypeRuleId, result.CycleEndDate));
                if (before is null || !before.Result.SameAs(result))
                {
                    changes.Add(new CycleEndChange(employeeId, typeId, before, result));
                }
            }

            // Stored cycle ends that no longer exist (the joining date or the cycle changed), unless in a closed year.
            var keys = results.Select(r => (r.LeaveTypeRuleId, r.CycleEndDate)).ToHashSet();
            changes.AddRange(current
                .Where(l => !keys.Contains((l.Result.LeaveTypeRuleId, l.Result.CycleEndDate)) && !(l.Result.ForfeitDate < context.OpenFrom))
                .Select(l => new CycleEndChange(employeeId, typeId, l, null)));
        }

        return changes;
    }

    private async Task ApplyAsync(CycleEndChange change, int userId, CancellationToken cancellationToken)
    {
        if (change.Before is { } before)
        {
            await ledger.ReverseSourceAsync(LedgerSourceKind.CycleEnd, before.Id, userId, cancellationToken);
            await cycleEnds.SupersedeAsync(before.Id, userId, cancellationToken);
        }

        if (change.After is not { } result)
        {
            return;
        }

        var lineId = await cycleEnds.AddAsync(change.EmployeeId, result, userId, cancellationToken);
        var postings = new List<LedgerPosting>();
        if (result.Forfeited > 0m)
        {
            postings.Add(new LedgerPosting(change.EmployeeId, result.LeaveTypeId, result.LeaveTypeRuleId, LedgerEntryType.Forfeit, result.ForfeitDate,
                -result.Forfeited, LedgerSourceKind.CycleEnd, lineId, result.CycleEndDate, result.CycleStartDate));
        }

        if (result.Expired > 0m)
        {
            postings.Add(new LedgerPosting(change.EmployeeId, result.LeaveTypeId, result.LeaveTypeRuleId, LedgerEntryType.Forfeit, result.ExpiryForfeitDate!.Value,
                -result.Expired, LedgerSourceKind.CycleEnd, lineId, result.ExpiryDate, result.CycleStartDate));
        }

        if (postings.Count > 0)
        {
            await ledger.PostAsync(postings, userId, cancellationToken);
        }
    }

    /// <summary>A removed cycle end, shown in the preview as nothing carried or forfeited.</summary>
    private static CycleEndResult Removed(CycleEndResult before) =>
        before with { Remaining = 0m, Carried = 0m, ExpiryDate = null, UsedFromCarried = 0m, Forfeited = 0m, Expired = 0m };

    private static IReadOnlyList<CycleEndView> Views(
        IEnumerable<(int? Id, int EmployeeId, int LeaveTypeId, CycleEndResult Result, CycleEndResult? Before, DateTime? CreatedAt)> lines,
        EmployeeLeaveData data,
        Context context)
    {
        var people = data.Employees.ToDictionary(e => e.Id);
        return [.. lines
            .Select(l =>
            {
                var person = people.GetValueOrDefault(l.EmployeeId);
                var type = context.CachedLeaveType(l.LeaveTypeId);
                return new CycleEndView(l.Id, l.EmployeeId, person?.EmpCode, person?.FullName ?? $"Employee {Number(l.EmployeeId)}", type?.Description,
                    type?.Rules.FirstOrDefault(r => r.Id == l.Result.LeaveTypeRuleId)?.Description, l.Result, l.Before, l.CreatedAt);
            })
            .OrderBy(v => v.EmployeeName, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.EmployeeId).ThenBy(v => v.LeaveType).ThenBy(v => v.Result.CycleEndDate)];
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
            return "Leave is not enabled in Leave Setup, or it has no Leave Start Date, so no leave cycles can be closed.";
        }

        return (await processingMode.GetAsync(cancellationToken)).IsV2
            ? null
            : "Leave is still processed in legacy EMS, so V2 leave cycles cannot be closed.";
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
