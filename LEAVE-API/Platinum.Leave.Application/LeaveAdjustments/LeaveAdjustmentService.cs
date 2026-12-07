using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.LeaveAdjustments;

/// <summary>
/// What the entered adjustment would do: the balance of the chosen rule before and after, and every problem.
/// Errors block saving; warnings do not.
/// </summary>
public sealed record AdjustmentEvaluation(
    IReadOnlyList<RuleBalance> Balances,
    RuleBalance? Target,
    decimal? NewBalance,
    IReadOnlyList<FieldError> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool CanSave => Errors.Count == 0;
}

/// <summary>The checks of an adjustment as they apply when it is submitted or edited while pending.</summary>
/// <param name="Blocking">Problems that do not stop a draft but stop submission (V2 processing off).</param>
public sealed record AdjustmentSubmissionCheck(AdjustmentEvaluation Evaluation, BalanceUnit Unit, IReadOnlyList<string> Blocking);

/// <summary>
/// Leave Management › Leave Adjustments (V3 §34-49): Opening Balances, Adjustments (+/-) and Encashments, each against
/// one Leave Type rule (deduction priority). Every adjustment is saved as a draft without any balance effect, then
/// submitted for approval (<see cref="LeaveRequests.LeaveSubmissionService"/>); it changes the balance when it is finally
/// approved. An Opening Balance needs Capture Opening Balances. Approved adjustments are never cancelled (agreed
/// 2026-10-29): a mistake is corrected with a new adjustment.
/// <para>
/// Rules: the employee is entitled to the Leave Type on the effective date; the rule belongs to it; an Opening Balance is
/// dated at the Leave Start Date (Leave Setup) and is unique per employee and rule; other dates are not before the Leave
/// Start Date or the employee's joining date. Encashments need Allow Encashment, respect Min/Max Encashment and never
/// exceed the available balance. A reduction below zero is refused when the Leave Type does not allow negative leave,
/// and otherwise allowed down to its limit with a warning (no override).
/// </para>
/// </summary>
public sealed class LeaveAdjustmentService(
    IEmployeeLeaveDataReader employees,
    ILeaveSetupRepository setup,
    ILeaveProcessingModeReader processingMode,
    ILeaveTypeRepository leaveTypes,
    ILeaveBalanceReader balances,
    ILeaveAdjustmentRepository adjustments,
    FinancialYearGuard financialYear,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    SchemeChanges.SchemeChangeLeaveGuard? schemeChangeGuard = null)
{
    public const string OpeningBalanceIndex = "UX_Leave_Adjustment_OpeningBalance";

    /// <summary>The page's general reminders (shown with every preview; not a problem of the values).</summary>
    public const string OpeningBalanceReminder =
        "Attach the supporting documents, then submit the opening balance for approval; it updates the balance once approved.";

    public const string AdjustmentReminder =
        "Submit the adjustment for approval; it changes the balance once approved. A deduction is held as pending while it waits.";

    private const string ChangedMessage =
        "This adjustment was changed by another user after you opened it. Reload it to see their changes, then make your edits again.";

    public async Task<OperationResult<AdjustmentEvaluation>> PreviewAsync(int employeeId, LeaveAdjustmentDetails details, int? existingId, CancellationToken cancellationToken)
    {
        var evaluated = await EvaluateAsync(employeeId, details, existingId, cancellationToken);
        return evaluated is null
            ? OperationResult.NotFound<AdjustmentEvaluation>($"Employee {Number(employeeId)} was not found.")
            : OperationResult.Succeeded(evaluated.Evaluation);
    }

    /// <summary>Saves a draft; an Opening Balance needs <paramref name="mayCaptureOpeningBalances"/>.</summary>
    public Task<OperationResult<LeaveAdjustment>> CreateAsync(
        int employeeId,
        LeaveAdjustmentDetails details,
        bool mayCaptureOpeningBalances,
        CancellationToken cancellationToken) =>
        CreateAsync(employeeId, details, mayCaptureOpeningBalances, LeaveAdjustmentSource.Page, cancellationToken);

    /// <summary>Saves a draft captured through <paramref name="source"/> (the page, or a bulk upload).</summary>
    public async Task<OperationResult<LeaveAdjustment>> CreateAsync(
        int employeeId,
        LeaveAdjustmentDetails details,
        bool mayCaptureOpeningBalances,
        LeaveAdjustmentSource source,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (details.AdjustmentType == LeaveAdjustmentType.OpeningBalance && !mayCaptureOpeningBalances)
        {
            return OperationResult.Invalid<LeaveAdjustment>(nameof(LeaveAdjustmentDetails.AdjustmentType),
                "You do not have permission to capture opening balances (Platinum Leave - Capture Opening Balances).");
        }

        var evaluated = await EvaluateAsync(employeeId, details, null, cancellationToken);
        if (evaluated is null)
        {
            return OperationResult.NotFound<LeaveAdjustment>($"Employee {Number(employeeId)} was not found.");
        }

        if (!evaluated.Evaluation.CanSave)
        {
            return OperationResult.Invalid<LeaveAdjustment>(evaluated.Evaluation.Errors);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var adjustment = LeaveAdjustment.CreateDraft(employeeId, source, details, evaluated.Unit, userId, now);
        return await SaveAsync(async () =>
        {
            await adjustments.InsertAsync(adjustment, cancellationToken);
            await adjustments.AddHistoryAsync(LeaveAdjustmentHistory.Capture(adjustment, LeaveRequestChangeType.Created, null, userId, now), cancellationToken);
            return OperationResult.Succeeded(adjustment);
        }, cancellationToken);
    }

    /// <summary>Saves changes to a draft. Its type cannot change; a draft Opening Balance needs <paramref name="mayCaptureOpeningBalances"/>.</summary>
    public async Task<OperationResult<LeaveAdjustment>> UpdateDraftAsync(
        int id,
        long version,
        LeaveAdjustmentDetails details,
        bool mayCaptureOpeningBalances,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var current = await adjustments.GetAsync(id, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveAdjustment>("The adjustment does not exist.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveAdjustment>(ChangedMessage);
        }

        if (!current.IsDraft)
        {
            return OperationResult.Conflict<LeaveAdjustment>("Only draft adjustments can be edited.");
        }

        if ((details.AdjustmentType == LeaveAdjustmentType.OpeningBalance) != (current.AdjustmentType == LeaveAdjustmentType.OpeningBalance))
        {
            return OperationResult.Invalid<LeaveAdjustment>(nameof(LeaveAdjustmentDetails.AdjustmentType),
                current.AdjustmentType == LeaveAdjustmentType.OpeningBalance
                    ? "An opening balance cannot be changed into another type. Cancel it and capture a new adjustment."
                    : "A draft cannot become an opening balance. Capture the opening balance as a new adjustment.");
        }

        if (current.AdjustmentType == LeaveAdjustmentType.OpeningBalance && !mayCaptureOpeningBalances)
        {
            return OperationResult.Conflict<LeaveAdjustment>("You do not have permission to edit opening balances (Platinum Leave - Capture Opening Balances).");
        }

        var evaluated = (await EvaluateAsync(current.EmployeeId, details, id, cancellationToken))!;
        if (!evaluated.Evaluation.CanSave)
        {
            return OperationResult.Invalid<LeaveAdjustment>(evaluated.Evaluation.Errors);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var updated = current.WithDraftChanges(details, evaluated.Unit, userId, now);
        return await SaveAsync(async () =>
        {
            if (!await adjustments.TryUpdateAsync(updated, current, cancellationToken))
            {
                return OperationResult.Conflict<LeaveAdjustment>(ChangedMessage);
            }

            await adjustments.AddHistoryAsync(LeaveAdjustmentHistory.Capture(updated, LeaveRequestChangeType.Updated, null, userId, now), cancellationToken);
            return OperationResult.Succeeded(updated);
        }, cancellationToken);
    }

    /// <summary>
    /// Cancels a draft (only its capturer, V3 §44; an Opening Balance also needs <paramref name="mayCaptureOpeningBalances"/>).
    /// A submitted adjustment is cancelled through its approval run; an approved one is never cancelled.
    /// </summary>
    public async Task<OperationResult<LeaveAdjustment>> CancelAsync(int id, long version, string? reason, bool mayCaptureOpeningBalances, CancellationToken cancellationToken)
    {
        var current = await adjustments.GetAsync(id, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveAdjustment>("The adjustment does not exist.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveAdjustment>(ChangedMessage);
        }

        if (!current.IsDraft)
        {
            return OperationResult.Conflict<LeaveAdjustment>(current.Status == LeaveRequestStatus.Approved
                ? "Approved adjustments, encashments and opening balances cannot be cancelled. Capture a new adjustment to correct the balance."
                : "Only draft adjustments can be cancelled here.");
        }

        if (current.AdjustmentType == LeaveAdjustmentType.OpeningBalance && !mayCaptureOpeningBalances)
        {
            return OperationResult.Conflict<LeaveAdjustment>("You do not have permission to cancel opening balances (Platinum Leave - Capture Opening Balances).");
        }

        // V3 §44: only the user who captured an adjustment cancels it before it is submitted.
        if (current.CreatedBy != currentUser.UserId)
        {
            return OperationResult.Conflict<LeaveAdjustment>("Cancellation not allowed. Only the user who captured this adjustment can cancel it.");
        }

        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return OperationResult.Invalid<LeaveAdjustment>("CancellationReason", "Please Complete the Reason for Cancelation.");
        }

        if (trimmed.Length > LeaveRequestDetails.CancellationReasonMaxLength)
        {
            return OperationResult.Invalid<LeaveAdjustment>("CancellationReason",
                $"The reason for cancellation cannot be longer than {LeaveRequestDetails.CancellationReasonMaxLength} characters.");
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var cancelled = current.Cancelled(trimmed, userId, now);
        return await SaveAsync(async () =>
        {
            if (!await adjustments.TryUpdateAsync(cancelled, current, cancellationToken))
            {
                return OperationResult.Conflict<LeaveAdjustment>(ChangedMessage);
            }

            await adjustments.AddHistoryAsync(LeaveAdjustmentHistory.Capture(cancelled, LeaveRequestChangeType.Cancelled, trimmed, userId, now), cancellationToken);
            return OperationResult.Succeeded(cancelled);
        }, cancellationToken);
    }

    public Task<LeaveAdjustment?> GetAsync(int id, CancellationToken cancellationToken) => adjustments.GetAsync(id, cancellationToken);

    public Task<IReadOnlyList<LeaveAdjustmentSummary>> SearchAsync(int? employeeId, CancellationToken cancellationToken) =>
        adjustments.SearchAsync(employeeId, cancellationToken);

    public Task<IReadOnlyList<LeaveAdjustmentHistory>> GetHistoryAsync(int id, CancellationToken cancellationToken) =>
        adjustments.GetHistoryAsync(id, cancellationToken);

    /// <summary>
    /// Every check of the values for adjustment <paramref name="adjustmentId"/> (it does not compete with itself); null
    /// when the employee does not exist.
    /// </summary>
    public async Task<AdjustmentSubmissionCheck?> CheckAsync(int employeeId, LeaveAdjustmentDetails details, int adjustmentId, CancellationToken cancellationToken)
    {
        var evaluated = await EvaluateAsync(employeeId, details, adjustmentId, cancellationToken);
        return evaluated is null ? null : new AdjustmentSubmissionCheck(evaluated.Evaluation, evaluated.Unit, evaluated.Blocking);
    }

    private sealed record Evaluated(AdjustmentEvaluation Evaluation, BalanceUnit Unit, IReadOnlyList<string> Blocking);

    /// <summary>Null when the employee does not exist.</summary>
    private async Task<Evaluated?> EvaluateAsync(int employeeId, LeaveAdjustmentDetails details, int? existingId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var data = await employees.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.SingleOrDefault() is not { } employee)
        {
            return null;
        }

        var errors = details.Validate().ToList();
        var warnings = new List<string>();
        LeaveType? type = details.LeaveTypeId is int typeId ? await leaveTypes.GetAsync(typeId, cancellationToken) : null;
        if (details.LeaveTypeId is not null && type is null)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.LeaveTypeId), "Select a valid Leave Type."));
        }

        // As at the effective date: a deduction or encashment can only use credits dated on or before it (accrual design A2).
        var asOf = details.EffectiveDate ?? DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
        var ruleBalances = type is null ? [] : await balances.GetAsync(employeeId, type.Id, asOf, null, existingId, cancellationToken);
        var target = ruleBalances.FirstOrDefault(b => b.LeaveTypeRuleId == details.LeaveTypeRuleId);
        if (type is not null && details.LeaveTypeRuleId is not null && target is null)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.LeaveTypeRuleId), $"Select a deduction priority of {type.Description}."));
        }

        if (errors.Count > 0 || type is null || target is null)
        {
            return new Evaluated(new AdjustmentEvaluation(ruleBalances, target, null, errors, warnings), type?.BalanceUnit ?? BalanceUnit.Days, []);
        }

        var kind = details.AdjustmentType!.Value;
        var units = details.Units!.Value;
        var effective = details.EffectiveDate!.Value;
        var leaveSetup = await setup.GetAsync(cancellationToken);
        if (leaveSetup is not { EnableLeave: true, LeaveStartDate: DateOnly leaveStart })
        {
            errors.Add(new(string.Empty, "Leave is not enabled in Leave Setup, or it has no Leave Start Date."));
        }
        else if (kind == LeaveAdjustmentType.OpeningBalance)
        {
            if (effective != leaveStart)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.EffectiveDate), $"An opening balance is dated at the leave start date ({Date(leaveStart)})."));
            }

            if (employee.JoiningDate is DateOnly joined && joined > leaveStart)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.AdjustmentType),
                    $"The employee joined on {Date(joined)}, after the leave start date, so there is no opening balance to capture."));
            }

            if (await adjustments.FindLiveOpeningBalanceAsync(employeeId, target.LeaveTypeRuleId, existingId, cancellationToken) is { } existing)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.LeaveTypeRuleId),
                    $"The employee already has an opening balance for {target.Description} ({existing.DocumentNumber}). Cancel it first, or capture an adjustment."));
            }
        }
        else if (effective < leaveStart)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.EffectiveDate), $"The effective date cannot be before the leave start date ({Date(leaveStart)})."));
        }
        else if (await financialYear.EarliestOpenDateAsync(cancellationToken) is DateOnly open && effective < open)
        {
            // Opening Balances are exempt: they are always dated at the leave start date (take-on, not prior-year processing).
            errors.Add(new(nameof(LeaveAdjustmentDetails.EffectiveDate), FinancialYearLock.Message));
        }

        if (employee.JoiningDate is DateOnly start && effective < start && kind != LeaveAdjustmentType.OpeningBalance)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.EffectiveDate), $"The employee joined on {Date(start)}; the effective date cannot be before that."));
        }

        if (employee.EndDate is DateOnly left && effective > left)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.EffectiveDate), $"The employee's employment ends on {Date(left)}."));
        }

        var periods = LeaveEntitlement.Periods(data.Assignments, data.Extras, data.Schemes.ToDictionary(s => s.Id));
        if (LeaveEntitlement.FirstUncoveredDate(periods, type.Id, effective, effective) is not null)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.LeaveTypeId), $"The employee is not entitled to {type.Description} on {Date(effective)}."));
        }
        else if (schemeChangeGuard is not null && await schemeChangeGuard.RefusalAsync(employee.Id, type.Id, effective, cancellationToken) is { } ended)
        {
            errors.Add(new(nameof(LeaveAdjustmentDetails.EffectiveDate), ended));
        }

        var newBalance = target.Available + units;
        if (kind == LeaveAdjustmentType.Encashment)
        {
            var encashed = -units;
            if (!type.AllowEncashment)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.AdjustmentType), $"{type.Description} cannot be encashed (Allow Encashment is off)."));
            }
            else if (type.MinEncashment is decimal min && encashed < min)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.Units), $"At least {Units(min, type.BalanceUnit)} must be encashed."));
            }
            else if (type.MaxEncashment is decimal max && encashed > max)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.Units), $"At most {Units(max, type.BalanceUnit)} can be encashed."));
            }

            if (newBalance < 0m)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.Units), $"Only {Units(Math.Max(target.Available, 0m), type.BalanceUnit)} is available to encash."));
            }
        }
        else if (units < 0m && newBalance < 0m)
        {
            var totalAfter = ruleBalances.Sum(b => b.Available) + units;
            if (!type.AllowNegativeBalance)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.Units),
                    $"This would take {target.Description} below zero ({Units(newBalance, type.BalanceUnit)}), and {type.Description} does not allow negative leave."));
            }
            else if (type.NegativeBalanceLimit is decimal limit && totalAfter < -limit)
            {
                errors.Add(new(nameof(LeaveAdjustmentDetails.Units),
                    $"This would take {type.Description} below its negative limit of {Units(limit, type.BalanceUnit)}."));
            }
            else
            {
                warnings.Add($"This takes {target.Description} below zero ({Units(newBalance, type.BalanceUnit)}).");
            }
        }

        var blocking = new List<string>();
        if (!(await processingMode.GetAsync(cancellationToken)).IsV2)
        {
            if (kind == LeaveAdjustmentType.OpeningBalance)
            {
                errors.Add(new(string.Empty, "Leave is still processed in legacy EMS, so opening balances cannot be captured until V2 leave processing is switched on."));
            }
            else
            {
                const string legacy = "Leave is still processed in legacy EMS. This adjustment can be saved as a draft, but it cannot be submitted until V2 leave processing is switched on.";
                warnings.Add(legacy);
                blocking.Add(legacy);
            }
        }

        warnings.Add(kind == LeaveAdjustmentType.OpeningBalance ? OpeningBalanceReminder : AdjustmentReminder);

        return new Evaluated(new AdjustmentEvaluation(ruleBalances, target, newBalance, errors, warnings), type.BalanceUnit, blocking);
    }

    private async Task<OperationResult<LeaveAdjustment>> SaveAsync(Func<Task<OperationResult<LeaveAdjustment>>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await adjustments.ExecuteInTransactionAsync(work, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(OpeningBalanceIndex))
        {
            return OperationResult.Conflict<LeaveAdjustment>("Another user captured an opening balance for this employee and deduction priority meanwhile.");
        }
    }

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Units(decimal units, BalanceUnit unit) =>
        $"{units.ToString("0.##", CultureInfo.InvariantCulture)} {(unit == BalanceUnit.Hours ? "hour(s)" : "day(s)")}";
}
