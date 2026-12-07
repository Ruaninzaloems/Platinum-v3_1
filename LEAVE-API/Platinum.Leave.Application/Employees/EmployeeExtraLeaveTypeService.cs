using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>
/// Phase 3: additional Leave Types for one employee on the pre-engine path. An extra needs valid scheme-assignment
/// coverage for its whole period (consecutive assignments are fine; gaps, Not Entitled and invalid assignments are
/// not), may not overlap another extra of the same Leave Type, and never duplicates what the scheme provides: those
/// dates are split off as Superseded after the user confirms the preview. Every write re-reads the employee inside
/// one transaction holding the shared entitlement lock, applies the pre-engine gate and writes history.
/// </summary>
public sealed class EmployeeExtraLeaveTypeService(
    IEmployeeLeaveDataReader reader,
    IEmployeeAssignmentRepository assignments,
    IEmployeeExtraRepository extras,
    IEmployeeLeaveUsage usage,
    ILeaveSetupRepository leaveSetup,
    IConditionOfServiceLookup conditionsOfService,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    private const string ChangedMessage =
        "This additional Leave Type was changed by another user after you opened it. Reload the employee, then make your change again.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so this one was not saved. Wait a moment, then try again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public Task<OperationResult<EmployeeExtraLeaveType>> CreateAsync(
        int employeeId,
        ExtraLeaveTypeDetails details,
        ExtrasConfirmation? confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var shapeErrors = details.Validate();
        return shapeErrors.Count > 0
            ? Task.FromResult(OperationResult.Invalid<EmployeeExtraLeaveType>(shapeErrors))
            : LockedAsync(employeeId, async state =>
            {
                var plan = Validate(state, details, current: null, out var errors);
                return errors.Count > 0
                    ? OperationResult.Invalid<EmployeeExtraLeaveType>(errors)
                    : await SaveAsync(state, plan!, details.TrimmedReason, changeReason: null, confirmation, cancellationToken);
            }, cancellationToken);
    }

    /// <summary>Corrects dates or reason of an Active row. The Leave Type is fixed; the change reason is mandatory.</summary>
    public Task<OperationResult<EmployeeExtraLeaveType>> CorrectAsync(
        int employeeId,
        int extraId,
        long version,
        ExtraLeaveTypeDetails details,
        string? changeReason,
        ExtrasConfirmation? confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var reason = Trimmed(changeReason);
        var shapeErrors = details.Validate().ToList();
        if (reason is null)
        {
            shapeErrors.Add(new("ChangeReason", "A reason for the correction is required."));
        }

        if (shapeErrors.Count > 0)
        {
            return Task.FromResult(OperationResult.Invalid<EmployeeExtraLeaveType>(shapeErrors));
        }

        return LockedAsync(employeeId, async state =>
        {
            if (Target(state, extraId, version) is { } problem)
            {
                return problem;
            }

            var current = state.Data.Extras.Single(x => x.Id == extraId);
            if (current.Status != AssignmentStatus.Active)
            {
                return OperationResult.Invalid<EmployeeExtraLeaveType>(string.Empty,
                    "Only an active additional Leave Type can be corrected. A superseded segment follows the scheme; cancel it instead.");
            }

            if (details.LeaveTypeId != current.LeaveTypeId)
            {
                return OperationResult.Invalid<EmployeeExtraLeaveType>(nameof(ExtraLeaveTypeDetails.LeaveTypeId),
                    "The Leave Type cannot be changed. Cancel this additional Leave Type and add a new one.");
            }

            var plan = Validate(state, details, current, out var errors);
            if (errors.Count > 0)
            {
                return OperationResult.Invalid<EmployeeExtraLeaveType>(errors);
            }

            return plan!.Segments.Count == 1 && current.Matches(plan.Segments[0], details.TrimmedReason)
                ? OperationResult.Succeeded(current)
                : await SaveAsync(state, plan, details.TrimmedReason, reason, confirmation, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Cancels an Active or Superseded row: kept as Cancelled with history, never deleted.</summary>
    public Task<OperationResult<EmployeeExtraLeaveType>> CancelAsync(
        int employeeId,
        int extraId,
        long version,
        string? changeReason,
        CancellationToken cancellationToken)
    {
        var reason = Trimmed(changeReason);
        if (reason is null)
        {
            return Task.FromResult(OperationResult.Invalid<EmployeeExtraLeaveType>("ChangeReason", "A reason for the cancellation is required."));
        }

        return LockedAsync(employeeId, async state =>
        {
            if (Target(state, extraId, version) is { } problem)
            {
                return problem;
            }

            var current = state.Data.Extras.Single(x => x.Id == extraId);
            if (current.Status == AssignmentStatus.Cancelled)
            {
                return OperationResult.Invalid<EmployeeExtraLeaveType>(string.Empty, "This additional Leave Type is already cancelled.");
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var cancelled = current.Cancelled(userId, now);
            if (!await extras.TryUpdateExtraAsync(cancelled, current, cancellationToken))
            {
                return OperationResult.Conflict<EmployeeExtraLeaveType>(ChangedMessage);
            }

            await extras.AddExtraHistoryAsync(
                EmployeeExtraLeaveTypeHistory.Capture(cancelled, ExtraChangeType.Cancelled, Today, reason, userId, now),
                cancellationToken);
            return OperationResult.Succeeded(cancelled);
        }, cancellationToken);
    }

    private sealed record EmployeeState(EmployeeRecord Employee, EmployeeLeaveData Data, EvaluationContext Context);

    /// <summary>Employee, coverage, duplicate and scheme-provision checks; returns the row plan when valid.</summary>
    private static ExtraRowPlan? Validate(
        EmployeeState state,
        ExtraLeaveTypeDetails details,
        EmployeeExtraLeaveType? current,
        out List<FieldError> errors)
    {
        errors = [];
        var typeId = details.LeaveTypeId!.Value;
        var start = details.StartDate!.Value;
        var end = details.End;
        var names = state.Context.LeaveTypes.ToDictionary(t => t.Key, t => t.Value.Description);
        var name = ExtraReconciliation.Name(typeId, names);

        // Extras cannot bypass an employee whose assignments or employment need review.
        var evaluation = EmployeeLeaveEvaluator.Evaluate(state.Employee.Facts, state.Data.Assignments, [], state.Context);
        if (evaluation.Reasons.Count > 0)
        {
            errors.Add(new(string.Empty, $"The employee needs review: {evaluation.Reasons[0].Message} Resolve it before changing additional Leave Types."));
            return null;
        }

        if (!state.Context.LeaveTypes.ContainsKey(typeId))
        {
            errors.Add(new(nameof(ExtraLeaveTypeDetails.LeaveTypeId), "Select a valid Leave Type."));
            return null;
        }

        var duplicate = state.Data.Extras
            .Where(x => x.Status is AssignmentStatus.Active or AssignmentStatus.Superseded)
            .Where(x => x.Id != current?.Id && x.LeaveTypeId == typeId && x.StartDate <= end && start <= x.EndDate)
            .OrderBy(x => x.StartDate)
            .FirstOrDefault();
        if (duplicate is not null)
        {
            errors.Add(new(nameof(ExtraLeaveTypeDetails.StartDate),
                $"The employee already has {name} as an additional Leave Type {AssignmentRules.Period(duplicate.StartDate, duplicate.EndDate)}" +
                (duplicate.Status == AssignmentStatus.Superseded ? " (currently provided by the scheme)" : string.Empty) + "; periods may not overlap."));
        }

        foreach (var issue in EmployeeLeaveEvaluator.ExtraIssues(state.Employee.Facts, typeId, start, end, state.Data.Assignments, state.Context))
        {
            errors.Add(new(FieldFor(issue.Code), issue.Message));
        }

        if (errors.Count > 0)
        {
            return null;
        }

        var provision = ExtraCoverage.Segments(typeId, start, end, state.Data.Assignments, state.Context.Schemes);
        if (provision.All(segment => segment.Provider is not null))
        {
            errors.Add(new(nameof(ExtraLeaveTypeDetails.LeaveTypeId),
                $"{provision[0].Provider!.SchemeDescription} already provides {name} for the whole period; no additional Leave Type is needed."));
            return null;
        }

        return ExtraCoverage.PlanRow(current, typeId, AssignmentStatus.Active, provision, resolution: null);
    }

    /// <summary>A split (part of the period provided by the scheme) needs the user's confirmation of the preview.</summary>
    private async Task<OperationResult<EmployeeExtraLeaveType>> SaveAsync(
        EmployeeState state,
        ExtraRowPlan plan,
        string? reason,
        string? changeReason,
        ExtrasConfirmation? confirmation,
        CancellationToken cancellationToken)
    {
        if (plan.Segments.Count > 1)
        {
            var names = state.Context.LeaveTypes.ToDictionary(t => t.Key, t => t.Value.Description);
            var impact = ExtraReconciliation.Impact([new EmployeeExtrasPlan(state.Employee.Id, state.Employee.FullName, [plan])], names);
            if (ExtraReconciliation.ConfirmationProblem(impact, confirmation ?? ExtrasConfirmation.None) is { } problem)
            {
                return OperationResult.ConfirmationRequired<EmployeeExtraLeaveType>(impact, problem);
            }
        }

        var saved = await ExtraReconciliation.ApplyAsync(
            extras, state.Employee.Id, plan, reason, changeReason, currentUser.UserId, UtcNowToTheSecond(), Today, cancellationToken);
        return OperationResult.Succeeded(saved);
    }

    private async Task<OperationResult<EmployeeExtraLeaveType>> LockedAsync(
        int employeeId,
        Func<EmployeeState, Task<OperationResult<EmployeeExtraLeaveType>>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            return await assignments.ExecuteLockedAsync(async () =>
            {
                var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
                if (data.Employees.Count == 0)
                {
                    return OperationResult.NotFound<EmployeeExtraLeaveType>("The employee no longer exists.");
                }

                var check = await usage.CheckAsync(employeeId, cancellationToken);
                if (!check.Allowed)
                {
                    return OperationResult.Conflict<EmployeeExtraLeaveType>(check.Message ?? "Direct changes are not allowed for this employee.");
                }

                var conditions = (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);
                var context = new EvaluationContext(
                    Today,
                    (await leaveSetup.GetAsync(cancellationToken))?.LeaveStartDate,
                    data.Schemes.ToDictionary(s => s.Id),
                    data.LeaveTypes.ToDictionary(t => t.Id),
                    conditions);
                return await work(new EmployeeState(data.Employees[0], data, context));
            }, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<EmployeeExtraLeaveType>(LockMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<EmployeeExtraLeaveType>(ChangedMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            // UX_Leave_EmployeeLeaveType_*: another save created an overlapping Active row at the same time.
            return OperationResult.Conflict<EmployeeExtraLeaveType>(ChangedMessage);
        }
    }

    private static OperationResult<EmployeeExtraLeaveType>? Target(EmployeeState state, int extraId, long version)
    {
        var target = state.Data.Extras.FirstOrDefault(x => x.Id == extraId);
        if (target is null)
        {
            return OperationResult.NotFound<EmployeeExtraLeaveType>("The additional Leave Type no longer exists for this employee.");
        }

        return target.Version != version ? OperationResult.Conflict<EmployeeExtraLeaveType>(ChangedMessage) : null;
    }

    private static string FieldFor(string code) => code switch
    {
        "ExtraLeaveTypeMissing" or "ExtraLeaveTypeValidity" or "ExtraGender" => nameof(ExtraLeaveTypeDetails.LeaveTypeId),
        "ExtraBeforeV2Start" or "ExtraOutsideEmployment" => nameof(ExtraLeaveTypeDetails.StartDate),
        _ => string.Empty,
    };

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
