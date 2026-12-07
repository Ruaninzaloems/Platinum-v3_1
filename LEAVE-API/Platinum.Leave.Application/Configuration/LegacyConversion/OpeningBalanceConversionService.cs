using System.Globalization;
using Platinum.Leave.Application.BulkUploads;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.Configuration.LegacyConversion;

/// <summary>HR's choice for a negative legacy balance (V2 never loads one without a decision).</summary>
public enum NegativeBalanceDecision
{
    /// <summary>Not decided yet: the balance is not loaded.</summary>
    None = 0,

    /// <summary>Load the negative balance (V2 checks it like any opening balance).</summary>
    Load = 1,

    /// <summary>Leave it out: the employee starts on zero for that rule.</summary>
    LeaveOut = 2,
}

public sealed record NegativeBalanceChoice(int EmployeeId, int LegacyLeaveTypeId, NegativeBalanceDecision Decision);

public enum OpeningBalanceStatus
{
    /// <summary>Will be loaded.</summary>
    Ready,

    /// <summary>A negative balance waiting for HR's decision.</summary>
    NeedsDecision,

    /// <summary>A negative balance HR chose to leave out.</summary>
    LeftOut,

    /// <summary>Cannot be loaded; <see cref="OpeningBalanceRow.Messages"/> says why.</summary>
    NotConverted,
}

/// <param name="RowNumber">Stable row number (also the bulk upload row number of a loaded balance).</param>
/// <param name="Units">The balance at the close of the day before the Leave Start Date (Leave Register method).</param>
/// <param name="StartDateUnits">The plain sum by start date; differs when leave spans the cut-over or the calendar has other days.</param>
public sealed record OpeningBalanceRow(
    int RowNumber,
    int EmployeeId,
    string EmployeeNumber,
    string FullName,
    int LegacyLeaveTypeId,
    string LegacyLeaveType,
    string? LeaveType,
    string? Rule,
    int? LeaveTypeRuleId,
    decimal Units,
    decimal StartDateUnits,
    OpeningBalanceStatus Status,
    NegativeBalanceDecision Decision,
    IReadOnlyList<string> Messages)
{
    public bool Differs => Math.Abs(Units - StartDateUnits) >= 0.01m;
}

/// <param name="Token">Fingerprint of the balances that will be loaded; the conversion is refused when they change.</param>
/// <param name="AsAt">The balances are at the close of this day (the day before the Leave Start Date).</param>
/// <param name="GenderExcluded">Maternity balances of men and Paternity balances of women, left out as the Leave Register does.</param>
/// <param name="Left">Balances of employees whose employment has ended.</param>
public sealed record OpeningBalancePreview(
    string Token,
    DateOnly LeaveStartDate,
    DateOnly AsAt,
    IReadOnlyList<OpeningBalanceRow> Rows,
    int ZeroBalances,
    int GenderExcluded,
    int Left,
    string? LoadBlocker = null)
{
    public int Ready => Rows.Count(r => r.Status == OpeningBalanceStatus.Ready);

    public int NeedsDecision => Rows.Count(r => r.Status == OpeningBalanceStatus.NeedsDecision);

    public int LeftOut => Rows.Count(r => r.Status == OpeningBalanceStatus.LeftOut);

    public int NotConverted => Rows.Count(r => r.Status == OpeningBalanceStatus.NotConverted);
}

/// <param name="UploadBatchId">The bulk upload batch (BU-{id}) the opening balances were submitted in.</param>
public sealed record OpeningBalanceResult(int Loaded, int? UploadBatchId, bool ApprovedAutomatically, OpeningBalancePreview Preview);

/// <summary>
/// Converts legacy leave balances into V2 opening balances (agreed 2026-11-09). The balance of every current employee
/// per legacy Leave Type is calculated like the legacy Leave Register (dbo.Payroll_LeaveRegister_Legacy) at the close of
/// the day before the Leave Start Date: nothing dated on or after the Leave Start Date counts, because the V2 engine
/// accrues, grants and forfeits from then on (and leave taken since is uploaded separately). The legacy Leave Type maps
/// to the V2 rule converted from it (Leave Type and rule names, as the configuration conversion created them). Negative
/// balances are loaded only when HR decides so. The balances are checked and loaded through the opening-balance bulk
/// upload: ONE batch, all or nothing, submitted for approval like any bulk upload. It can be run again: employees who
/// already have an opening balance for a rule are reported, not loaded twice.
/// </summary>
public sealed class OpeningBalanceConversionService(
    ILegacyConversionStore legacy,
    IEmployeeLeaveDataReader employees,
    ILeaveSchemeRepository schemes,
    ILeaveSetupRepository setup,
    TransactionUploadService upload,
    ILeaveProcessingModeReader processingMode,
    ApprovalWorkflows.ApprovalWorkflowService approvals,
    ApprovalRouting.ApprovalProcessingOptions approvalOptions,
    TimeProvider timeProvider,
    Abstractions.IOperationProgress? operationProgress = null)
{
    private readonly Abstractions.IOperationProgress progress = operationProgress ?? Abstractions.NoOperationProgress.Instance;

    public const string SetupRequiredMessage = "Leave Setup has no Leave Start Date, so there is no date to take the balances on.";

    /// <summary>Const_LeaveClassification_sys: Maternity Leave and Paternity Leave (the register's gender filter).</summary>
    private const int MaternityClassification = 3;
    private const int PaternityClassification = 9;

    /// <summary>Const_Gender: 1 Female, 2 Male.</summary>
    private const int Female = 1;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<OperationResult<OpeningBalancePreview>> PreviewAsync(
        IReadOnlyList<NegativeBalanceChoice> choices,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(choices);
        var plan = await PlanAsync(choices, cancellationToken);
        return plan is null
            ? OperationResult.Conflict<OpeningBalancePreview>(SetupRequiredMessage)
            : OperationResult.Succeeded(plan.Preview);
    }

    /// <summary>
    /// Re-checks everything and loads every Ready balance as one opening-balance bulk upload batch, or nothing (Conflict
    /// with the new preview when the balances to load no longer match <paramref name="token"/>).
    /// </summary>
    public async Task<OperationResult<OpeningBalanceResult>> ConvertAsync(
        string? token,
        IReadOnlyList<NegativeBalanceChoice> choices,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(choices);
        progress.Report("Calculating the legacy balances and checking them again");
        var plan = await PlanAsync(choices, cancellationToken);
        if (plan is null)
        {
            return OperationResult.Conflict<OpeningBalanceResult>(SetupRequiredMessage);
        }

        if (!string.Equals(plan.Preview.Token, token, StringComparison.Ordinal))
        {
            return new OperationResult<OpeningBalanceResult>(
                OperationStatus.Conflict, new OpeningBalanceResult(0, null, false, plan.Preview), [], TransactionUploadService.ChangedMessage);
        }

        if (plan.Preview.LoadBlocker is { } blocker)
        {
            return new OperationResult<OpeningBalanceResult>(
                OperationStatus.Conflict, new OpeningBalanceResult(0, null, false, plan.Preview), [], blocker);
        }

        var ready = plan.Preview.Rows.Where(r => r.Status == OpeningBalanceStatus.Ready).Select(r => r.RowNumber).ToHashSet();
        if (ready.Count == 0)
        {
            return OperationResult.Invalid<OpeningBalanceResult>(string.Empty, "There are no opening balances to load.");
        }

        // The import validates every balance again, row by row, like a single opening balance; this service's token
        // already proved the balances are the ones checked, so the import's own token is not compared.
        var asAt = plan.Preview.AsAt.ToString("dd/MM/yyyy", Invariant);
        var result = await upload.ImportAsync(
            TransactionUploadType.OpeningBalance,
            [.. plan.UploadRows.Where(row => ready.Contains(row.RowNumber))],
            token,
            $"Legacy opening balances at {asAt}",
            $"Converted from the legacy leave system: balances at the close of {asAt}.",
            cancellationToken,
            compareToken: false);

        if (result.Status == OperationStatus.Succeeded)
        {
            return OperationResult.Succeeded(new OpeningBalanceResult(result.Value!.Imported, result.Value.UploadBatchId, result.Value.ApprovedAutomatically, plan.Preview));
        }

        // Rows the import refused (row numbers are this preview's) show the import's reasons.
        var refused = (result.Value?.Preview.Rows ?? [])
            .Where(r => r.Status == UploadRowStatus.Error)
            .ToDictionary(r => r.RowNumber, r => r.Errors);
        var preview = refused.Count == 0 ? plan.Preview : plan.Preview with
        {
            Rows = [.. plan.Preview.Rows.Select(row => refused.TryGetValue(row.RowNumber, out var errors)
                ? row with { Status = OpeningBalanceStatus.NotConverted, Messages = [.. errors, .. row.Messages] }
                : row)],
        };
        return new OperationResult<OpeningBalanceResult>(result.Status, new OpeningBalanceResult(0, null, false, preview), result.Errors, result.Message);
    }

    /// <summary>The reason recorded on every converted opening balance.</summary>
    public static string Reason(DateOnly asAt) =>
        $"Opening balance from the legacy leave system at the close of {asAt.ToString("dd/MM/yyyy", Invariant)}.";

    private async Task<Plan?> PlanAsync(IReadOnlyList<NegativeBalanceChoice> choices, CancellationToken cancellationToken)
    {
        var leaveSetup = await setup.GetAsync(cancellationToken);
        if (leaveSetup?.LeaveStartDate is not DateOnly leaveStart)
        {
            return null;
        }

        var leaveEnabled = leaveSetup.EnableLeave;
        var asAt = leaveStart.AddDays(-1);
        var today = Today;
        var balances = await legacy.ReadBalancesAsync(leaveStart, cancellationToken);
        var config = await legacy.ReadLegacyAsync(cancellationToken);
        var data = await employees.LoadAsync(cancellationToken);
        var people = data.Employees.ToDictionary(e => e.Id);
        var rules = RuleMap(config, await schemes.GetLeaveTypesAsync(cancellationToken));
        var decisions = choices
            .GroupBy(c => (c.EmployeeId, c.LegacyLeaveTypeId))
            .ToDictionary(g => g.Key, g => g.Last().Decision);

        var zero = 0;
        var gender = 0;
        var left = 0;
        var candidates = new List<(EmployeeRecord Employee, LegacyBalance Balance, string LegacyName, Target? Target, NegativeBalanceDecision Decision, OpeningBalanceStatus? Status, List<string> Messages)>();
        foreach (var balance in balances)
        {
            if (balance.RegisterUnits == 0m)
            {
                zero++;
                continue;
            }

            if (!people.TryGetValue(balance.EmployeeId, out var employee) || employee.EndDate is DateOnly ended && ended < today)
            {
                left++;
                continue;
            }

            if (balance.LeaveClassificationId == (employee.GenderId == Female ? PaternityClassification : MaternityClassification))
            {
                gender++;
                continue;
            }

            var legacyName = rules.LegacyNames.GetValueOrDefault(balance.LegacyLeaveTypeId)
                ?? $"Legacy leave type {balance.LegacyLeaveTypeId.ToString(Invariant)}";
            var messages = new List<string>();
            var target = rules.Targets.GetValueOrDefault(balance.LegacyLeaveTypeId);
            OpeningBalanceStatus? status = null;
            var decision = decisions.GetValueOrDefault((balance.EmployeeId, balance.LegacyLeaveTypeId));
            if (target is null)
            {
                status = OpeningBalanceStatus.NotConverted;
                messages.Add(rules.Missing.GetValueOrDefault(balance.LegacyLeaveTypeId)
                    ?? "This legacy leave type has no deduction priority in Platinum Leave.");
            }
            else if (balance.RegisterUnits < 0m)
            {
                messages.Add($"Negative legacy balance ({Units(balance.RegisterUnits)} days).");
                if (decision == NegativeBalanceDecision.None)
                {
                    status = OpeningBalanceStatus.NeedsDecision;
                }
                else if (decision == NegativeBalanceDecision.LeaveOut)
                {
                    status = OpeningBalanceStatus.LeftOut;
                    messages.Add("HR chose to leave it out: the employee starts on zero.");
                }
            }

            if (Math.Abs(balance.RegisterUnits - balance.StartDateUnits) >= 0.01m)
            {
                messages.Add($"The Leave Register method gives {Units(balance.RegisterUnits)} days; the transactions by start date add up to " +
                    $"{Units(balance.StartDateUnits)} (leave spanning {asAt.ToString("dd/MM/yyyy", Invariant)}, or calendar days that differ from the days requested).");
            }

            candidates.Add((employee, balance, legacyName, target, decision, status, messages));
        }

        // Stable order and row numbers: by employee name, then V2 Leave Type and deduction priority.
        candidates = [.. candidates
            .OrderBy(c => c.Employee.FullName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Employee.Id)
            .ThenBy(c => c.Target?.LeaveType ?? c.LegacyName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Target?.Priority ?? int.MaxValue)
            .ThenBy(c => c.Balance.LegacyLeaveTypeId)];

        var reason = Reason(asAt);
        var uploadRows = new List<TransactionUploadRow>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var c = candidates[index];
            if (c.Status is null)
            {
                uploadRows.Add(new TransactionUploadRow(index + 1, new Dictionary<string, string?>
                {
                    [TransactionUploadColumns.EmployeeId] = c.Employee.Id.ToString(Invariant),
                    [TransactionUploadColumns.LeaveTypeRuleId] = c.Target!.RuleId.ToString(Invariant),
                    [TransactionUploadColumns.Units] = c.Balance.RegisterUnits.ToString("0.####", Invariant),
                    [TransactionUploadColumns.EffectiveDate] = null,
                    [TransactionUploadColumns.Reason] = reason,
                    [TransactionUploadColumns.ManualDocumentNumber] = null,
                }));
            }
        }

        // The single opening-balance rules (LeaveAdjustmentService), checked for every balance at once: checking each one
        // through the capture services takes ~20 queries a balance. The load still validates every row that way.
        var blockers = new List<string>();
        if (!leaveEnabled)
        {
            blockers.Add("Leave is not enabled in Leave Setup, or it has no Leave Start Date.");
        }

        if (!(await processingMode.GetAsync(cancellationToken)).IsV2)
        {
            blockers.Add("Leave is still processed in legacy EMS, so opening balances cannot be captured until V2 leave processing is switched on.");
        }

        var existing = (await legacy.ReadLiveOpeningBalancesAsync(cancellationToken))
            .GroupBy(o => (o.EmployeeId, o.LeaveTypeRuleId))
            .ToDictionary(g => g.Key, g => g.First().DocumentNumber);
        var schemesById = data.Schemes.ToDictionary(s => s.Id);
        var assignments = data.Assignments.ToLookup(a => a.EmployeeId);
        var extras = data.Extras.ToLookup(x => x.EmployeeId);

        var rows = new List<OpeningBalanceRow>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var c = candidates[index];
            var status = c.Status;
            var messages = c.Messages;
            if (status is null)
            {
                var errors = new List<string>(blockers);
                errors.AddRange(Check(c.Employee, c.Target!, c.Balance.RegisterUnits, leaveStart, existing,
                    LeaveEntitlement.Periods(assignments[c.Employee.Id], extras[c.Employee.Id], schemesById)));
                status = errors.Count == 0 ? OpeningBalanceStatus.Ready : OpeningBalanceStatus.NotConverted;
                messages = [.. errors, .. messages];
            }

            rows.Add(new OpeningBalanceRow(
                index + 1,
                c.Employee.Id,
                c.Employee.Id.ToString("D8", Invariant),
                c.Employee.FullName,
                c.Balance.LegacyLeaveTypeId,
                c.LegacyName,
                c.Target?.LeaveType,
                c.Target?.Rule,
                c.Target?.RuleId,
                c.Balance.RegisterUnits,
                c.Balance.StartDateUnits,
                status.Value,
                c.Decision,
                messages));
        }

        return new Plan(new OpeningBalancePreview(Token(rows), leaveStart, asAt, rows, zero, gender, left, await LoadBlockerAsync(cancellationToken)), uploadRows);
    }

    /// <summary>
    /// Why the balances cannot be loaded now, checked before the load starts (the load would only find out at its very end, after
    /// minutes of work, and roll everything back): the batch is submitted into the default Bulk Upload workflow.
    /// </summary>
    private async Task<string?> LoadBlockerAsync(CancellationToken cancellationToken)
    {
        if (!approvalOptions.SubmissionEnabled)
        {
            return ApprovalRouting.ApprovalEngine.SubmissionOffMessage;
        }

        var snapshot = await approvals.LoadAsync(cancellationToken);
        var bulkUpload = Domain.ApprovalWorkflows.ApprovalTransactionType.BulkUpload;
        if (!snapshot.Setups.TryGetValue(bulkUpload, out var approvalSetup))
        {
            return "Bulk Upload has no approval method, so the balances cannot be submitted. Choose the Configured method for Bulk Upload under " +
                "Leave Approvals › Setup, and create an active default Bulk Upload workflow under Leave Approvals › Approval Workflows.";
        }

        if (approvalSetup.Method != Domain.ApprovalWorkflows.ApprovalMethod.Configured)
        {
            return "Bulk Upload must use the Configured approval method. Change it under Leave Approvals › Setup.";
        }

        return snapshot.ActiveDefault(bulkUpload) is null
            ? "There is no active default Bulk Upload approval workflow, so the balances cannot be submitted. Set one up under Leave Approvals › Approval Workflows."
            : null;
    }

    /// <summary>
    /// The checks of a single opening balance (LeaveAdjustmentService), with the same messages: joined on or before the
    /// Leave Start Date, still employed on it, the deduction priority valid on it, entitled to the Leave Type on it, no
    /// other live opening balance for the employee and rule, and not below zero.
    /// </summary>
    private static IEnumerable<string> Check(
        EmployeeRecord employee,
        Target target,
        decimal units,
        DateOnly leaveStart,
        Dictionary<(int EmployeeId, int LeaveTypeRuleId), string> existing,
        IReadOnlyList<EntitlementPeriod> periods)
    {
        if (employee.JoiningDate is DateOnly joined && joined > leaveStart)
        {
            yield return $"The employee joined on {Date(joined)}, after the leave start date, so there is no opening balance to capture.";
        }

        if (employee.EndDate is DateOnly ended && leaveStart > ended)
        {
            yield return $"The employee's employment ends on {Date(ended)}.";
        }

        if (target.RuleStart > leaveStart || target.RuleEnd < leaveStart)
        {
            yield return $"Deduction priority \"{target.Rule}\" of {target.LeaveType} is not valid on {Date(leaveStart)}.";
        }

        if (LeaveEntitlement.FirstUncoveredDate(periods, target.LeaveTypeId, leaveStart, leaveStart) is not null)
        {
            yield return $"The employee is not entitled to {target.LeaveType} on {Date(leaveStart)}.";
        }

        if (existing.TryGetValue((employee.Id, target.RuleId), out var document))
        {
            yield return $"The employee already has an opening balance for {target.Rule} ({document}). Cancel it first, or capture an adjustment.";
        }

        if (units < 0m)
        {
            yield return target.AllowNegative
                ? $"This takes {target.Rule} below zero ({Units(units)} days). Platinum Leave does not load an opening balance below zero."
                : $"This would take {target.Rule} below zero ({Units(units)} days), and {target.LeaveType} does not allow negative leave.";
        }
    }

    /// <summary>Fingerprint of the balances that will be loaded: the conversion is refused when they change.</summary>
    private static string Token(IEnumerable<OpeningBalanceRow> rows)
    {
        var text = string.Join('\n', rows
            .Where(r => r.Status == OpeningBalanceStatus.Ready)
            .OrderBy(r => r.RowNumber)
            .Select(r => FormattableString.Invariant($"{r.RowNumber}|{r.EmployeeId}|{r.LeaveTypeRuleId}|{r.Units}")));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..32];
    }

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", Invariant);

    /// <summary>
    /// Legacy Leave Type → V2 rule: the legacy Leave Type belongs to one Absence Type (Payroll_AbsencePriority); the V2
    /// Leave Type has the Absence Type's (normalised) description and the rule the legacy Leave Type's, as the
    /// configuration conversion created them. When a description was changed afterwards, the balance is not converted.
    /// </summary>
    private static RuleTargets RuleMap(LegacyLeaveConfiguration config, IReadOnlyList<LeaveType> v2Types)
    {
        var absences = config.AbsenceTypes.ToDictionary(a => a.Id);
        var typesByName = v2Types
            .GroupBy(t => LegacyConversionPlanner.Normalize(t.Description), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.EndDate).First(), StringComparer.OrdinalIgnoreCase);
        var targets = new Dictionary<int, Target>();
        var missing = new Dictionary<int, string>();
        var names = new Dictionary<int, string>();
        foreach (var header in config.LeaveTypes)
        {
            var ruleName = LegacyConversionPlanner.RuleName(header);
            names[header.Id] = ruleName;
            var absenceId = config.Priorities.Where(p => p.LeaveTypeId == header.Id).OrderBy(p => p.Id).Select(p => p.AbsenceTypeId).FirstOrDefault();
            if (absenceId is not int id || !absences.TryGetValue(id, out var absence))
            {
                missing[header.Id] = "This legacy leave type belongs to no legacy Absence Type, so it has no Leave Type in Platinum Leave.";
                continue;
            }

            var typeName = LegacyConversionPlanner.Normalize(absence.Name);
            if (!typesByName.TryGetValue(typeName, out var type))
            {
                missing[header.Id] = $"Platinum Leave has no Leave Type \"{typeName}\" (it was not converted, or was renamed).";
                continue;
            }

            var rule = type.Rules
                .Where(r => string.Equals(LegacyConversionPlanner.Normalize(r.Description), ruleName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.EndDate)
                .FirstOrDefault();
            if (rule is null)
            {
                missing[header.Id] = $"Leave Type \"{type.Description}\" has no deduction priority \"{ruleName}\" (it was not converted, or was renamed).";
                continue;
            }

            targets[header.Id] = new Target(type.Id, type.Description, type.AllowNegativeBalance, rule.Description, rule.Id, rule.DeductionPriority, rule.StartDate, rule.EndDate);
        }

        return new RuleTargets(targets, missing, names);
    }

    private static string Units(decimal value) => value.ToString("0.##", Invariant);

    private sealed record Target(int LeaveTypeId, string LeaveType, bool AllowNegative, string Rule, int RuleId, int Priority, DateOnly RuleStart, DateOnly RuleEnd);

    private sealed record RuleTargets(Dictionary<int, Target> Targets, Dictionary<int, string> Missing, Dictionary<int, string> LegacyNames);

    private sealed record Plan(OpeningBalancePreview Preview, IReadOnlyList<TransactionUploadRow> UploadRows);
}
