using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveReasons;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Application.Configuration.PublicHolidays;
using Platinum.Leave.Application.Employees;
using Platinum.Leave.Application.LeaveDays;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.WorkSchedules;

namespace Platinum.Leave.Application.LeaveRequests;

public sealed record CaptureEmployee(int Id, string? EmpCode, string FullName, DateOnly? JoiningDate, DateOnly? EndDate, string? Shift, string? ShiftRotation);

/// <summary>A Leave Type the employee is (or was) entitled to, with its reasons and the employee's balances.</summary>
public sealed record CaptureLeaveType(
    int Id,
    string Description,
    LeaveBaseType LeaveBaseType,
    bool IncludePublicHolidays,
    BalanceUnit BalanceUnit,
    bool AllowNegativeBalance,
    decimal? NegativeBalanceLimit,
    bool DocumentRequired,
    bool AllowEncashment,
    decimal? MinEncashment,
    decimal? MaxEncashment,
    IReadOnlyList<EntitlementPeriod> Entitlement,
    IReadOnlyList<LeaveReasonChoice> Reasons,
    IReadOnlyList<RuleBalance> Balances);

/// <param name="V2ProcessingActive">AAAA_ConfigSettings LeaveProcessingVersion = V2. Drafts can be prepared without it; submission needs it.</param>
public sealed record CaptureContext(
    CaptureEmployee Employee,
    bool V2ProcessingActive,
    DateOnly? LeaveStartDate,
    IReadOnlyList<CaptureLeaveType> LeaveTypes,
    IReadOnlyList<string> Notices);

/// <summary>
/// Everything a capture page shows for the entered values. <see cref="Errors"/> block saving; <see cref="Warnings"/>
/// do not block a draft but every one of them blocks submission (reason, balance, a required document, V2 processing).
/// </summary>
public sealed record CaptureEvaluation(
    LeaveDayCalculation? Calculation,
    AllocationResult? Allocation,
    IReadOnlyList<RuleBalance> Balances,
    IReadOnlyList<FieldError> Errors,
    IReadOnlyList<string> Warnings,
    DocumentRequirement? DocumentRequirement = null)
{
    public bool CanSave => Errors.Count == 0;
}

/// <summary>The checks of a request as they apply when it is submitted or edited while pending.</summary>
/// <param name="Reason">The chosen Reason for Leave, to snapshot on the request.</param>
public sealed record RequestSubmissionCheck(CaptureEvaluation Evaluation, LeaveReasonChoice? Reason);

/// <summary>
/// Capture Leave (HR) and Request Leave (Self-Service): work out what entered leave would charge and save it as a draft.
/// Drafts never touch balances. Submission, pending edits and cancellation of submitted leave are in
/// <see cref="LeaveSubmissionService"/>.
/// <para>
/// <paramref name="restrictToEmployeeId"/> parameters: Self-Service passes the user's own employee so a user can only
/// read or change their own requests; HR passes null.
/// </para>
/// </summary>
public sealed class LeaveCaptureService(
    IEmployeeLeaveDataReader employees,
    ILeaveSetupRepository setup,
    ILeaveProcessingModeReader processingMode,
    ILeaveTypeRepository leaveTypes,
    ILeaveReasonRepository reasons,
    IWorkScheduleReader schedules,
    PublicHolidayCalendar publicHolidays,
    ILeaveBalanceReader balances,
    ILeaveRequestRepository requests,
    ILeaveDocumentRepository documents,
    FinancialYearGuard financialYear,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    SchemeChanges.SchemeChangeLeaveGuard? schemeChangeGuard = null)
{
    public const string ActiveDayIndex = "UX_Leave_RequestDay_Employee_Date_Active";

    private const string ChangedMessage =
        "This leave request was changed by another user after you opened it. Reload it to see their changes, then make your edits again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<OperationResult<CaptureContext>> GetContextAsync(int employeeId, CancellationToken cancellationToken)
    {
        var data = await employees.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.SingleOrDefault() is not { } employee)
        {
            return OperationResult.NotFound<CaptureContext>($"Employee {Number(employeeId)} was not found.");
        }

        var leaveSetup = await setup.GetAsync(cancellationToken);
        var mode = await processingMode.GetAsync(cancellationToken);
        var periods = Entitlement(data);
        var earliest = Later(leaveSetup?.LeaveStartDate, employee.JoiningDate);
        var reasonsByType = await ReasonsByTypeAsync(cancellationToken);

        var types = new List<CaptureLeaveType>();
        foreach (var typeId in periods.Where(p => earliest is null || p.EndDate >= earliest).Select(p => p.LeaveTypeId).Distinct())
        {
            if (await leaveTypes.GetAsync(typeId, cancellationToken) is not { } type)
            {
                continue;
            }

            types.Add(new CaptureLeaveType(
                type.Id,
                type.Description,
                type.LeaveBaseType,
                type.IncludePublicHolidays,
                type.BalanceUnit,
                type.AllowNegativeBalance,
                type.NegativeBalanceLimit,
                type.DocumentRequired,
                type.AllowEncashment,
                type.MinEncashment,
                type.MaxEncashment,
                [.. periods.Where(p => p.LeaveTypeId == typeId)],
                reasonsByType.GetValueOrDefault(typeId, []),
                await balances.GetAsync(employeeId, typeId, Today, null, null, cancellationToken)));
        }

        var notices = new List<string>();
        if (leaveSetup is not { EnableLeave: true })
        {
            notices.Add("Leave is not enabled in Leave Setup, so leave cannot be captured.");
        }

        if (!mode.IsV2)
        {
            notices.Add("This municipality still processes leave in legacy EMS. Drafts can be prepared, but they cannot be submitted until V2 leave processing is switched on.");
        }

        if (types.Count == 0)
        {
            notices.Add("The employee is not entitled to any Leave Type. Assign a leave scheme on the Employee Leave Schemes page.");
        }

        return OperationResult.Succeeded(new CaptureContext(
            new CaptureEmployee(employee.Id, employee.EmpCode, employee.FullName, employee.JoiningDate, employee.EndDate, employee.Shift, employee.ShiftRotation),
            mode.IsV2,
            leaveSetup?.LeaveStartDate,
            [.. types.OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase)],
            notices));
    }

    /// <summary>What the entered values would charge, and every problem with them, without saving anything.</summary>
    public async Task<OperationResult<CaptureEvaluation>> PreviewAsync(
        int employeeId,
        LeaveRequestDetails details,
        int? existingRequestId,
        CancellationToken cancellationToken)
    {
        var evaluated = await EvaluateAsync(employeeId, details, existingRequestId, cancellationToken);
        return evaluated is null
            ? OperationResult.NotFound<CaptureEvaluation>($"Employee {Number(employeeId)} was not found.")
            : OperationResult.Succeeded(evaluated.Evaluation);
    }

    public async Task<OperationResult<LeaveRequest>> CreateDraftAsync(
        LeaveRequestSource source,
        int employeeId,
        LeaveRequestDetails details,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var evaluated = await EvaluateAsync(employeeId, details, null, cancellationToken);
        if (evaluated is null)
        {
            return OperationResult.NotFound<LeaveRequest>($"Employee {Number(employeeId)} was not found.");
        }

        if (!evaluated.Evaluation.CanSave)
        {
            return OperationResult.Invalid<LeaveRequest>(evaluated.Evaluation.Errors);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var request = LeaveRequest.CreateDraft(employeeId, source, details, evaluated.Reason, evaluated.Evaluation.Calculation!, userId, now);
        return await SaveAsync(async () =>
        {
            await requests.InsertAsync(request, cancellationToken);
            await requests.AddHistoryAsync(LeaveRequestHistory.Capture(request, LeaveRequestChangeType.Created, null, userId, now), cancellationToken);
            return OperationResult.Succeeded(request);
        }, cancellationToken);
    }

    public async Task<OperationResult<LeaveRequest>> UpdateDraftAsync(
        int id,
        long version,
        LeaveRequestDetails details,
        int? restrictToEmployeeId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var current = await GetAsync(id, restrictToEmployeeId, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveRequest>("The leave request does not exist.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveRequest>(ChangedMessage);
        }

        if (!current.IsDraft)
        {
            return OperationResult.Conflict<LeaveRequest>("Only draft leave requests can be edited.");
        }

        var evaluated = (await EvaluateAsync(current.EmployeeId, details, id, cancellationToken))!;
        if (!evaluated.Evaluation.CanSave)
        {
            return OperationResult.Invalid<LeaveRequest>(evaluated.Evaluation.Errors);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var updated = current.WithDraftChanges(details, evaluated.Reason, evaluated.Evaluation.Calculation!, userId, now);
        return await SaveAsync(async () =>
        {
            if (!await requests.TryUpdateAsync(updated, current, cancellationToken))
            {
                return OperationResult.Conflict<LeaveRequest>(ChangedMessage);
            }

            await requests.AddHistoryAsync(LeaveRequestHistory.Capture(updated, LeaveRequestChangeType.Updated, null, userId, now), cancellationToken);
            return OperationResult.Succeeded(updated);
        }, cancellationToken);
    }

    /// <summary>Cancels a draft (V3: a reason is mandatory). Its dates become free for other leave.</summary>
    public async Task<OperationResult<LeaveRequest>> CancelDraftAsync(
        int id,
        long version,
        string? reason,
        int? restrictToEmployeeId,
        CancellationToken cancellationToken)
    {
        var current = await GetAsync(id, restrictToEmployeeId, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveRequest>("The leave request does not exist.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveRequest>(ChangedMessage);
        }

        if (!current.IsDraft)
        {
            return OperationResult.Conflict<LeaveRequest>("Only draft leave requests can be cancelled here.");
        }

        if (current.CreatedBy != currentUser.UserId)
        {
            return OperationResult.Forbidden<LeaveRequest>("Only the person who captured this draft can cancel it.");
        }

        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return OperationResult.Invalid<LeaveRequest>("CancellationReason", "Please Complete the Reason for Cancelation.");
        }

        if (trimmed.Length > LeaveRequestDetails.CancellationReasonMaxLength)
        {
            return OperationResult.Invalid<LeaveRequest>("CancellationReason",
                $"The reason for cancellation cannot be longer than {LeaveRequestDetails.CancellationReasonMaxLength} characters.");
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var cancelled = current.Cancelled(trimmed, userId, now);
        return await SaveAsync(async () =>
        {
            if (!await requests.TryUpdateAsync(cancelled, current, cancellationToken))
            {
                return OperationResult.Conflict<LeaveRequest>(ChangedMessage);
            }

            await requests.AddHistoryAsync(LeaveRequestHistory.Capture(cancelled, LeaveRequestChangeType.Cancelled, trimmed, userId, now), cancellationToken);
            return OperationResult.Succeeded(cancelled);
        }, cancellationToken);
    }

    /// <summary>The request, or null when it does not exist or belongs to another employee than <paramref name="restrictToEmployeeId"/>.</summary>
    public async Task<LeaveRequest?> GetAsync(int id, int? restrictToEmployeeId, CancellationToken cancellationToken)
    {
        var request = await requests.GetAsync(id, cancellationToken);
        return request is not null && (restrictToEmployeeId is null || request.EmployeeId == restrictToEmployeeId) ? request : null;
    }

    public Task<IReadOnlyList<LeaveRequestSummary>> SearchAsync(LeaveRequestSearch search, CancellationToken cancellationToken) =>
        requests.SearchAsync(search, cancellationToken);

    public Task<IReadOnlyList<LeaveRequestHistory>> GetHistoryAsync(int id, CancellationToken cancellationToken) =>
        requests.GetHistoryAsync(id, cancellationToken);

    /// <summary>
    /// Every check of the values for <paramref name="requestId"/> (its own reservation does not compete with it); null
    /// when the employee does not exist. Errors and warnings both block submission.
    /// </summary>
    public async Task<RequestSubmissionCheck?> CheckAsync(int employeeId, LeaveRequestDetails details, int requestId, CancellationToken cancellationToken)
    {
        var evaluated = await EvaluateAsync(employeeId, details, requestId, cancellationToken);
        return evaluated is null ? null : new RequestSubmissionCheck(evaluated.Evaluation, evaluated.Reason);
    }

    private sealed record Evaluated(CaptureEvaluation Evaluation, LeaveReasonChoice? Reason);

    /// <summary>Null when the employee does not exist.</summary>
    private async Task<Evaluated?> EvaluateAsync(int employeeId, LeaveRequestDetails details, int? existingRequestId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var data = await employees.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.SingleOrDefault() is not { } employee)
        {
            return null;
        }

        var errors = details.Validate().ToList();
        var warnings = new List<string>();
        if (errors.Count > 0)
        {
            return new Evaluated(new CaptureEvaluation(null, null, [], errors, warnings), null);
        }

        var start = details.StartDate!.Value;
        var end = details.EndDate!.Value;
        if (end.DayNumber - start.DayNumber + 1 > LeaveDayService.MaxRangeDays)
        {
            errors.Add(new(nameof(LeaveRequestDetails.EndDate), $"A leave request cannot be longer than {LeaveDayService.MaxRangeDays} days."));
            return new Evaluated(new CaptureEvaluation(null, null, [], errors, warnings), null);
        }

        var leaveSetup = await setup.GetAsync(cancellationToken);
        if (leaveSetup is not { EnableLeave: true })
        {
            errors.Add(new(string.Empty, "Leave is not enabled in Leave Setup, so leave cannot be captured."));
        }
        else if (leaveSetup.LeaveStartDate is DateOnly v2Start && start < v2Start)
        {
            errors.Add(new(nameof(LeaveRequestDetails.StartDate),
                $"Leave before the leave start date ({Date(v2Start)}) is not captured here; it is part of the opening balance."));
        }
        else if (await financialYear.EarliestOpenDateAsync(cancellationToken) is DateOnly open && start < open)
        {
            errors.Add(new(nameof(LeaveRequestDetails.StartDate), FinancialYearLock.Message));
        }

        if (employee.JoiningDate is not DateOnly joined)
        {
            errors.Add(new(string.Empty, "The employee has no joining date. Correct the employee record in EMS."));
        }
        else if (start < joined)
        {
            errors.Add(new(nameof(LeaveRequestDetails.StartDate), $"The employee joined on {Date(joined)}; leave cannot start before that."));
        }

        if (employee.EndDate is DateOnly left && end > left)
        {
            errors.Add(new(nameof(LeaveRequestDetails.EndDate), $"The employee's employment ends on {Date(left)}; leave cannot end after that."));
        }

        var type = await leaveTypes.GetAsync(details.LeaveTypeId!.Value, cancellationToken);
        if (type is null)
        {
            errors.Add(new(nameof(LeaveRequestDetails.LeaveTypeId), "Select a valid Leave Type."));
            return new Evaluated(new CaptureEvaluation(null, null, [], errors, warnings), null);
        }

        if (start < type.StartDate || end > type.EndDate)
        {
            errors.Add(new(nameof(LeaveRequestDetails.LeaveTypeId),
                $"{type.Description} is only valid from {Date(type.StartDate)}" +
                (type.EndDate == ValueRules.OpenEndDate ? "." : $" to {Date(type.EndDate)}.")));
        }
        else if (LeaveEntitlement.FirstUncoveredDate(Entitlement(data), type.Id, start, end) is DateOnly uncovered)
        {
            errors.Add(new(nameof(LeaveRequestDetails.LeaveTypeId),
                $"The employee is not entitled to {type.Description} on {Date(uncovered)}. Check the employee's leave scheme and additional Leave Types."));
        }
        else if (schemeChangeGuard is not null && await schemeChangeGuard.RefusalAsync(employee.Id, type.Id, start, cancellationToken) is { } ended)
        {
            errors.Add(new(nameof(LeaveRequestDetails.StartDate), ended));
        }

        var typeReasons = (await ReasonsByTypeAsync(cancellationToken)).GetValueOrDefault(type.Id, []);
        LeaveReasonChoice? reason = null;
        if (details.LeaveReasonId is int reasonId)
        {
            reason = typeReasons.FirstOrDefault(r => r.Id == reasonId);
            if (reason is null)
            {
                errors.Add(new(nameof(LeaveRequestDetails.LeaveReasonId), $"Select an enabled Reason for Leave of {type.Description}."));
            }
        }
        else if (typeReasons.Count == 0)
        {
            warnings.Add($"No Reasons for Leave are set up for {type.Description}. A reason is required to submit, so one must be added on the Reasons for Leave page.");
        }
        else
        {
            warnings.Add("A Reason for Leave is required before the request can be submitted.");
        }

        var calculation = await CalculateAsync(employeeId, type, details.DayRequest, cancellationToken);
        if (!calculation.Succeeded)
        {
            errors.Add(new(string.Empty, calculation.Error!.Message));
        }
        else if (calculation.TotalUnits == 0m)
        {
            errors.Add(new(nameof(LeaveRequestDetails.EndDate), "The selected dates contain no leave days to charge (only off days or public holidays)."));
        }

        var overlaps = await requests.FindOverlapsAsync(employeeId, start, end, existingRequestId, cancellationToken);
        if (overlaps.Count > 0)
        {
            var first = overlaps.OrderBy(o => o.Date).First();
            errors.Add(new(nameof(LeaveRequestDetails.StartDate),
                $"Leave is already captured for {Date(first.Date)}" + (overlaps.Count > 1 ? $" and {Number(overlaps.Count - 1)} other date(s)" : string.Empty) +
                $" (document {Number(first.LeaveRequestId)}). Leave cannot overlap."));
        }

        // As at the first leave date: credits dated later join each bucket from their own date (accrual design A2).
        var ruleBalances = await balances.GetAsync(employeeId, type.Id, start, existingRequestId, null, cancellationToken);
        AllocationResult? allocation = null;
        if (calculation.Succeeded && calculation.TotalUnits > 0m)
        {
            if (ruleBalances.Count == 0)
            {
                warnings.Add($"{type.Description} has no deduction priority rules, so no balance can be used.");
            }
            else
            {
                allocation = LeaveDayAllocator.Allocate(calculation.Days, Buckets(ruleBalances), NegativeAllowanceFor(type, ruleBalances, start));
                if (!allocation.Succeeded)
                {
                    warnings.Add($"Insufficient balance: {Units(allocation.Shortfall, type.BalanceUnit)} more than the employee has available. The request cannot be submitted unless the balance allows it.");
                }
            }
        }

        if (!(await processingMode.GetAsync(cancellationToken)).IsV2)
        {
            warnings.Add("Leave is still processed in legacy EMS. This request can be saved as a draft but cannot be submitted until V2 leave processing is switched on.");
        }

        DocumentRequirement? documentRequirement = null;
        if (calculation.Succeeded && calculation.TotalUnits > 0m)
        {
            var rule = DocumentRule.For(type);
            var occurrences = 1 + (rule.CountsOccurrences
                ? await requests.CountOccurrencesAsync(employeeId, type.Id, start.AddDays(-7 * rule.OccurrencePeriodWeeks!.Value), start, existingRequestId, cancellationToken)
                : 0);
            documentRequirement = DocumentRequirements.Evaluate(rule, calculation, occurrences);

            // A saved request knows its documents; for a new one the page checks the files queued for upload.
            if (documentRequirement.Required && existingRequestId is int savedId
                && (await documents.GetForOwnerAsync(DocumentOwnerRef.Request(savedId), cancellationToken)).Count == 0)
            {
                warnings.Add($"{DocumentRequirement.MissingMessage} {documentRequirement.Reason}");
            }
        }

        return new Evaluated(new CaptureEvaluation(calculation.Succeeded ? calculation : null, allocation, ruleBalances, errors, warnings, documentRequirement), reason);
    }

    private async Task<LeaveDayCalculation> CalculateAsync(int employeeId, LeaveType type, LeaveDayRequest request, CancellationToken cancellationToken)
    {
        var data = await schedules.LoadAsync(employeeId, cancellationToken);
        var schedule = data is null
            ? new WorkScheduleResult([], new ScheduleError(ScheduleProblem.NoRotation, "The employee was not found."), null)
            : WorkScheduleResolver.Resolve(data.Employee, data.Rotation, data.Shifts, request.From, request.To);
        var holidays = await publicHolidays.GetHolidaysAsync(request.From, request.To, cancellationToken);
        return LeaveDayCalculator.Calculate(LeaveDayRules.For(type), request, schedule, holidays);
    }

    private static List<AllocationBucket> Buckets(IReadOnlyList<RuleBalance> ruleBalances) =>
        [.. ruleBalances.Select(b => new AllocationBucket(b.LeaveTypeRuleId, b.DeductionPriority, b.Available, b.LaterCredits))];

    /// <summary>
    /// Negative leave goes to deduction priority 1 (agreed 2026-10-20): the lowest-numbered rule valid on the leave start
    /// date, or the lowest-numbered rule when none is. A blank limit means unlimited. Negative already used in that rule
    /// reduces what is left of the limit.
    /// </summary>
    private static NegativeAllowance? NegativeAllowanceFor(LeaveType type, IReadOnlyList<RuleBalance> ruleBalances, DateOnly start)
    {
        if (!type.AllowNegativeBalance)
        {
            return null;
        }

        var first = ruleBalances.Where(b => b.RuleStartDate <= start && start <= b.RuleEndDate).OrderBy(b => b.DeductionPriority).FirstOrDefault()
            ?? ruleBalances.OrderBy(b => b.DeductionPriority).First();
        decimal? remaining = type.NegativeBalanceLimit is decimal limit ? Math.Max(0m, limit + Math.Min(0m, first.Available)) : null;
        return new NegativeAllowance(first.LeaveTypeRuleId, remaining);
    }

    private static IReadOnlyList<EntitlementPeriod> Entitlement(EmployeeLeaveData data) =>
        LeaveEntitlement.Periods(data.Assignments, data.Extras, data.Schemes.ToDictionary(s => s.Id));

    private async Task<Dictionary<int, List<LeaveReasonChoice>>> ReasonsByTypeAsync(CancellationToken cancellationToken) =>
        (await reasons.GetAllAsync(cancellationToken))
            .Where(r => r.Enabled)
            .GroupBy(r => r.LeaveTypeId)
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Description, StringComparer.OrdinalIgnoreCase).Select(r => new LeaveReasonChoice(r.Id, r.Description)).ToList());

    private async Task<OperationResult<LeaveRequest>> SaveAsync(Func<Task<OperationResult<LeaveRequest>>> work, CancellationToken cancellationToken)
    {
        try
        {
            return await requests.ExecuteInTransactionAsync(work, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(ActiveDayIndex))
        {
            return OperationResult.Conflict<LeaveRequest>("Other leave was captured for some of these dates while you were working. Check the dates and try again.");
        }
    }

    private static DateOnly? Later(DateOnly? first, DateOnly? second) =>
        first is null ? second : second is null ? first : (first > second ? first : second);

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
