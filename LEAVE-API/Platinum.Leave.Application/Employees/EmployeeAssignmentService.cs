using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Configuration.LeaveSchemes;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>The employee page: current values, evaluation, every assignment row and the schemes they may be assigned to.</summary>
public sealed record EmployeeAssignmentDetail(
    EmployeeLeaveRow Row,
    IReadOnlyList<EmployeeLeaveAssignment> Assignments,
    IReadOnlyList<SchemeFacts> Schemes,
    LeaveProcessingMode Mode,
    DateOnly? V2StartDate,
    DateOnly Today,
    DirectChangeCheck DirectChanges,
    IReadOnlyList<SchemeLeaveType> SchemeLeaveTypes,
    IReadOnlyList<EmployeeExtraLeaveType> Extras,
    IReadOnlyList<LeaveTypeFacts> LeaveTypes,
    int GenderId);

/// <summary>A Leave Type in the employee's current scheme on the evaluation date.</summary>
/// <param name="AppliesToEmployee">False when the Leave Type is limited to another gender.</param>
public sealed record SchemeLeaveType(int LeaveTypeId, string Description, int LeaveClassificationId, bool AppliesToEmployee);

/// <summary>
/// Phase 2: initial scheme assignments, explicit Not Entitled decisions, corrections and cancellations on the
/// pre-engine path. Every write re-reads Payroll_Employee and the assignments inside one transaction holding the
/// shared entitlement lock, validates the whole period, updates conditionally on the version, and writes history.
/// Rows are never deleted. Preparation is allowed in legacy mode; nothing is processed until V2 mode.
/// </summary>
public sealed class EmployeeAssignmentService(
    IEmployeeLeaveDataReader reader,
    IEmployeeAssignmentRepository repository,
    IEmployeeExtraRepository extras,
    IEmployeeLeaveUsage usage,
    ILeaveProcessingModeReader modeReader,
    ILeaveSetupRepository leaveSetup,
    IConditionOfServiceLookup conditionsOfService,
    IUserDirectory users,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    private const string ChangedMessage =
        "This assignment was changed by another user after you opened it. Reload the employee, then make your change again.";

    private const string LockMessage =
        "Another leave entitlement change is being saved right now, so this one was not saved. Wait a moment, then try again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public async Task<EmployeeAssignmentDetail?> GetDetailAsync(int employeeId, CancellationToken cancellationToken)
    {
        var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.Count == 0)
        {
            return null;
        }

        var employee = data.Employees[0];
        var v2Start = await V2StartAsync(cancellationToken);
        var conditions = await ConditionNamesAsync(cancellationToken);
        var schemes = data.Schemes.ToDictionary(s => s.Id);
        var context = new EvaluationContext(Today, v2Start, schemes, data.LeaveTypes.ToDictionary(t => t.Id), conditions);
        var evaluation = EmployeeLeaveEvaluator.Evaluate(employee.Facts, data.Assignments, data.Extras, context);
        var scheme = evaluation.CurrentAssignment?.LeaveSchemeId is int id ? schemes.GetValueOrDefault(id)?.Description : null;

        return new EmployeeAssignmentDetail(
            new EmployeeLeaveRow(employee, evaluation, scheme),
            [.. data.Assignments.OrderBy(a => a.StartDate).ThenBy(a => a.Id)],
            data.Schemes,
            await modeReader.GetAsync(cancellationToken),
            v2Start,
            Today,
            await usage.CheckAsync(employeeId, cancellationToken),
            SchemeLeaveTypes(evaluation, schemes, data.LeaveTypes, employee.GenderId),
            [.. data.Extras.OrderBy(x => x.StartDate).ThenBy(x => x.Id)],
            data.LeaveTypes,
            employee.GenderId);
    }

    private SchemeLeaveType[] SchemeLeaveTypes(
        EmployeeLeaveEvaluation evaluation,
        Dictionary<int, SchemeFacts> schemes,
        IReadOnlyList<LeaveTypeFacts> leaveTypes,
        int genderId)
    {
        if (evaluation.CurrentAssignment?.LeaveSchemeId is not int schemeId || !schemes.TryGetValue(schemeId, out var scheme))
        {
            return [];
        }

        var date = evaluation.EvaluationDate ?? Today;
        var types = leaveTypes.ToDictionary(t => t.Id);
        return [.. scheme.Links
            .Where(l => l.StartDate <= date && date <= l.EndDate && types.ContainsKey(l.LeaveTypeId))
            .Select(l => types[l.LeaveTypeId])
            .DistinctBy(t => t.Id)
            .OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase)
            .Select(t => new SchemeLeaveType(t.Id, t.Description, t.LeaveClassificationId, t.ApplicableGenderId is null || t.ApplicableGenderId == genderId))];
    }

    /// <summary>Adds a scheme or Not Entitled period. A reason is required only for Not Entitled.</summary>
    public async Task<OperationResult<EmployeeLeaveAssignment>> CreateAsync(int employeeId, AssignmentDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var shapeErrors = details.Validate();
        if (shapeErrors.Count > 0)
        {
            return OperationResult.Invalid<EmployeeLeaveAssignment>(shapeErrors);
        }

        return await LockedAsync(async () =>
        {
            var (data, refused) = await LoadEmployeeAsync(employeeId, cancellationToken);
            if (refused is not null)
            {
                return refused;
            }

            var active = (await repository.GetAssignmentsAsync(employeeId, cancellationToken)).Where(a => a.Status == AssignmentStatus.Active).ToList();
            var errors = await RuleErrorsAsync(details, data!.Employees[0].Facts, active, cancellationToken);
            if (errors.Count > 0)
            {
                return OperationResult.Invalid<EmployeeLeaveAssignment>(errors);
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var assignment = EmployeeLeaveAssignment.Create(employeeId, details, userId, now);
            await repository.InsertAsync(assignment, cancellationToken);
            await repository.AddHistoryAsync(
                EmployeeLeaveAssignmentHistory.Capture(assignment, AssignmentChangeType.Created, Today, details.TrimmedReason, userId, now),
                cancellationToken);
            return OperationResult.Succeeded(assignment);
        }, cancellationToken);
    }

    public Task<OperationResult<EmployeeLeaveAssignment>> CorrectAsync(
        int employeeId,
        int assignmentId,
        long version,
        AssignmentDetails details,
        string? changeReason,
        CancellationToken cancellationToken) =>
        CorrectAsync(employeeId, assignmentId, version, details, changeReason, ExtrasConfirmation.None, cancellationToken);

    /// <summary>
    /// Corrects scheme, dates or reason on the pre-engine path. The type is fixed; the change reason is mandatory.
    /// Additional Leave Types may not be left without scheme coverage; when the corrected scheme provides (or stops
    /// providing) one of them, the previewed split or resolution must be confirmed.
    /// </summary>
    public async Task<OperationResult<EmployeeLeaveAssignment>> CorrectAsync(
        int employeeId,
        int assignmentId,
        long version,
        AssignmentDetails details,
        string? changeReason,
        ExtrasConfirmation confirmation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(confirmation);
        var reason = Trimmed(changeReason);
        var shapeErrors = details.Validate().ToList();
        if (reason is null)
        {
            shapeErrors.Add(new("ChangeReason", "A reason for the correction is required."));
        }

        if (shapeErrors.Count > 0)
        {
            return OperationResult.Invalid<EmployeeLeaveAssignment>(shapeErrors);
        }

        return await LockedAsync(async () =>
        {
            var (data, refused) = await LoadEmployeeAsync(employeeId, cancellationToken);
            if (refused is not null)
            {
                return refused;
            }

            var all = await repository.GetAssignmentsAsync(employeeId, cancellationToken);
            if (Target(all, assignmentId, version) is { } problem)
            {
                return problem;
            }

            var current = all.Single(a => a.Id == assignmentId);
            if (details.AssignmentType != current.AssignmentType)
            {
                return OperationResult.Invalid<EmployeeLeaveAssignment>(nameof(AssignmentDetails.AssignmentType),
                    "The assignment type cannot be changed. Cancel this assignment and add a new one.");
            }

            var others = all.Where(a => a.Status == AssignmentStatus.Active && a.Id != assignmentId).ToList();
            var errors = await RuleErrorsAsync(details, data!.Employees[0].Facts, others, cancellationToken);
            if (errors.Count > 0)
            {
                return OperationResult.Invalid<EmployeeLeaveAssignment>(errors);
            }

            if (current.HasSameValues(details))
            {
                return OperationResult.Succeeded(current);
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var updated = current.WithChanges(details, userId, now);
            var (extraPlans, extrasRefusal) = PlanExtras(data, [.. all.Where(a => a.Id != assignmentId), updated], confirmation);
            if (extrasRefusal is not null)
            {
                return extrasRefusal;
            }

            if (!await repository.TryUpdateAsync(updated, current, cancellationToken))
            {
                return OperationResult.Conflict<EmployeeLeaveAssignment>(ChangedMessage);
            }

            var onlyEnded = updated.LeaveSchemeId == current.LeaveSchemeId && updated.StartDate == current.StartDate
                && string.Equals(updated.Reason, current.Reason, StringComparison.Ordinal) && updated.EndDate < current.EndDate;
            await repository.AddHistoryAsync(
                EmployeeLeaveAssignmentHistory.Capture(updated, onlyEnded ? AssignmentChangeType.Ended : AssignmentChangeType.Updated, Today, reason, userId, now),
                cancellationToken);
            foreach (var plan in extraPlans)
            {
                await ExtraReconciliation.ApplyAsync(
                    extras, employeeId, plan, null, confirmation.TrimmedChangeReason ?? reason, userId, now, Today, cancellationToken);
            }

            return OperationResult.Succeeded(updated);
        }, cancellationToken);
    }

    /// <summary>
    /// Cancels an assignment on the pre-engine path: kept as Cancelled with history, never deleted. Refused while
    /// additional Leave Types depend on its scheme coverage (they must be ended or cancelled first).
    /// </summary>
    public async Task<OperationResult<EmployeeLeaveAssignment>> CancelAsync(
        int employeeId,
        int assignmentId,
        long version,
        string? changeReason,
        CancellationToken cancellationToken)
    {
        var reason = Trimmed(changeReason);
        if (reason is null)
        {
            return OperationResult.Invalid<EmployeeLeaveAssignment>("ChangeReason", "A reason for the cancellation is required.");
        }

        return await LockedAsync(async () =>
        {
            var (data, refused) = await LoadEmployeeAsync(employeeId, cancellationToken);
            if (refused is not null)
            {
                return refused;
            }

            var all = await repository.GetAssignmentsAsync(employeeId, cancellationToken);
            if (Target(all, assignmentId, version) is { } problem)
            {
                return problem;
            }

            var current = all.Single(a => a.Id == assignmentId);
            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var cancelled = current.Cancelled(userId, now);
            var (_, extrasRefusal) = PlanExtras(data!, [.. all.Where(a => a.Id != assignmentId)], ExtrasConfirmation.None);
            if (extrasRefusal is not null)
            {
                return extrasRefusal;
            }

            if (!await repository.TryUpdateAsync(cancelled, current, cancellationToken))
            {
                return OperationResult.Conflict<EmployeeLeaveAssignment>(ChangedMessage);
            }

            await repository.AddHistoryAsync(
                EmployeeLeaveAssignmentHistory.Capture(cancelled, AssignmentChangeType.Cancelled, Today, reason, userId, now),
                cancellationToken);
            return OperationResult.Succeeded(cancelled);
        }, cancellationToken);
    }

    /// <summary>The employee's additional Leave Type history, most recent first.</summary>
    public async Task<IReadOnlyList<ExtraLeaveTypeHistoryEntry>?> GetExtraHistoryAsync(int employeeId, CancellationToken cancellationToken)
    {
        var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.Count == 0)
        {
            return null;
        }

        var history = await extras.GetExtraHistoryAsync(employeeId, cancellationToken);
        var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy).Distinct(), cancellationToken);
        var linkSchemes = data.Schemes.SelectMany(s => s.Links.Select(l => (l.Id, s.Description))).ToDictionary(x => x.Id, x => x.Description);
        return ExtraLeaveTypeHistoryBuilder.Build(history, data.LeaveTypes.ToDictionary(t => t.Id, t => t.Description), linkSchemes, names);
    }

    public async Task<IReadOnlyList<EmployeeAssignmentHistoryEntry>?> GetHistoryAsync(int employeeId, CancellationToken cancellationToken)
    {
        var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.Count == 0)
        {
            return null;
        }

        var history = await repository.GetHistoryAsync(employeeId, cancellationToken);
        var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy).Distinct(), cancellationToken);
        var schemes = data.Schemes.ToDictionary(s => s.Id, s => s.Description);
        return EmployeeAssignmentHistoryBuilder.Build(history, schemes, names);
    }

    private async Task<OperationResult<EmployeeLeaveAssignment>> LockedAsync(
        Func<Task<OperationResult<EmployeeLeaveAssignment>>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            return await repository.ExecuteLockedAsync(work, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<EmployeeLeaveAssignment>(LockMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<EmployeeLeaveAssignment>(ChangedMessage);
        }
        catch (UniqueConstraintViolationException)
        {
            // UX_Leave_EmployeeAssignment_*: another save created an overlapping Active row at the same time.
            return OperationResult.Conflict<EmployeeLeaveAssignment>(ChangedMessage);
        }
    }

    /// <summary>Re-reads the employee (current Payroll_Employee values and V2 rows) and applies the pre-engine gate.</summary>
    private async Task<(EmployeeLeaveData? Data, OperationResult<EmployeeLeaveAssignment>? Refused)> LoadEmployeeAsync(int employeeId, CancellationToken cancellationToken)
    {
        var data = await reader.LoadForEmployeeAsync(employeeId, cancellationToken);
        if (data.Employees.Count == 0)
        {
            return (null, OperationResult.NotFound<EmployeeLeaveAssignment>("The employee no longer exists."));
        }

        var check = await usage.CheckAsync(employeeId, cancellationToken);
        return check.Allowed
            ? (data, null)
            : (null, OperationResult.Conflict<EmployeeLeaveAssignment>(check.Message ?? "Direct changes are not allowed for this employee."));
    }

    /// <summary>
    /// U3 for an assignment change: refuses to leave additional Leave Types without scheme coverage, and returns the
    /// row plans (with the user's resolutions) once the previewed impact is confirmed.
    /// </summary>
    private static (IReadOnlyList<ExtraRowPlan> Plans, OperationResult<EmployeeLeaveAssignment>? Refusal) PlanExtras(
        EmployeeLeaveData data,
        List<EmployeeLeaveAssignment> after,
        ExtrasConfirmation confirmation)
    {
        var names = data.LeaveTypes.ToDictionary(t => t.Id, t => t.Description);
        var uncovered = ExtraReconciliation.WithoutSchemeAssignment(after, data.Extras, names);
        if (uncovered.Count > 0)
        {
            return ([], OperationResult.Invalid<EmployeeLeaveAssignment>(string.Empty,
                $"This change would leave additional Leave Types without a scheme assignment: {string.Join("; ", uncovered)}. End or cancel them first."));
        }

        var schemes = data.Schemes.ToDictionary(s => s.Id);
        var basePlans = ExtraReconciliation.Plan(after, data.Extras, schemes, resolutions: null);
        if (basePlans.Count == 0)
        {
            return ([], null);
        }

        var employee = data.Employees[0];
        var impact = ExtraReconciliation.Impact([new EmployeeExtrasPlan(employee.Id, employee.FullName, basePlans)], names);
        return ExtraReconciliation.ConfirmationProblem(impact, confirmation) is { } problem
            ? ([], OperationResult.ConfirmationRequired<EmployeeLeaveAssignment>(impact, problem))
            : (ExtraReconciliation.Plan(after, data.Extras, schemes, confirmation.Resolutions), null);
    }

    private async Task<List<FieldError>> RuleErrorsAsync(
        AssignmentDetails details,
        EmployeeFacts employee,
        IReadOnlyList<EmployeeLeaveAssignment> otherActive,
        CancellationToken cancellationToken)
    {
        var schemes = await reader.LoadSchemesAsync(cancellationToken);
        var scheme = details.LeaveSchemeId is int id ? schemes.FirstOrDefault(s => s.Id == id) : null;
        return [.. AssignmentRules.Validate(details, employee, otherActive, scheme, await V2StartAsync(cancellationToken), await ConditionNamesAsync(cancellationToken))];
    }

    private static OperationResult<EmployeeLeaveAssignment>? Target(IReadOnlyList<EmployeeLeaveAssignment> all, int assignmentId, long version)
    {
        var target = all.FirstOrDefault(a => a.Id == assignmentId);
        if (target is null)
        {
            return OperationResult.NotFound<EmployeeLeaveAssignment>("The assignment no longer exists for this employee.");
        }

        if (target.Version != version)
        {
            return OperationResult.Conflict<EmployeeLeaveAssignment>(ChangedMessage);
        }

        return target.Status != AssignmentStatus.Active
            ? OperationResult.Invalid<EmployeeLeaveAssignment>(string.Empty, "A cancelled assignment cannot be changed.")
            : null;
    }

    private async Task<DateOnly?> V2StartAsync(CancellationToken cancellationToken) =>
        (await leaveSetup.GetAsync(cancellationToken))?.LeaveStartDate;

    private async Task<IReadOnlyDictionary<int, string>> ConditionNamesAsync(CancellationToken cancellationToken) =>
        (await conditionsOfService.GetAllAsync(cancellationToken)).ToDictionary(item => item.Id, item => item.Name);

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}

/// <summary>One entry of the employee's assignment history, most recent first.</summary>
public sealed record EmployeeAssignmentHistoryEntry(
    long Id,
    int AssignmentId,
    AssignmentChangeType ChangeType,
    DateOnly EffectiveDate,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate,
    string? ChangeReason,
    IReadOnlyList<HistoryFieldChange> Changes);

public static class EmployeeAssignmentHistoryBuilder
{
    public static IReadOnlyList<EmployeeAssignmentHistoryEntry> Build(
        IEnumerable<EmployeeLeaveAssignmentHistory> snapshots,
        IReadOnlyDictionary<int, string> schemeNames,
        IReadOnlyDictionary<int, string> userNames)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(schemeNames);
        ArgumentNullException.ThrowIfNull(userNames);

        string Assigned(EmployeeLeaveAssignmentHistory h) => h.AssignmentType == AssignmentType.NotEntitled
            ? "Not Entitled"
            : h.LeaveSchemeId is int id ? schemeNames.GetValueOrDefault(id) ?? $"Scheme {id}" : "—";

        var entries = new List<EmployeeAssignmentHistoryEntry>();
        foreach (var assignment in snapshots.GroupBy(h => h.EmployeeAssignmentId))
        {
            EmployeeLeaveAssignmentHistory? previous = null;
            foreach (var snapshot in assignment.OrderBy(h => h.ChangedDate).ThenBy(h => h.Id))
            {
                var changes = new List<HistoryFieldChange>();
                void Add(string field, string? before, string now)
                {
                    if (previous is null || !string.Equals(before, now, StringComparison.Ordinal))
                    {
                        changes.Add(new(field, previous is null ? null : before, now));
                    }
                }

                Add("Assignment", previous is null ? null : Assigned(previous), Assigned(snapshot));
                Add("Start Date", previous is null ? null : AssignmentRules.Date(previous.StartDate), AssignmentRules.Date(snapshot.StartDate));
                Add("End Date", previous is null ? null : EndText(previous.EndDate), EndText(snapshot.EndDate));
                Add("Reason", previous?.Reason ?? "—", snapshot.Reason ?? "—");
                Add("Status", previous?.Status.ToString(), snapshot.Status.ToString());

                entries.Add(new EmployeeAssignmentHistoryEntry(
                    snapshot.Id,
                    snapshot.EmployeeAssignmentId,
                    snapshot.ChangeType,
                    snapshot.EffectiveDate,
                    snapshot.ChangedBy,
                    userNames.GetValueOrDefault(snapshot.ChangedBy),
                    snapshot.ChangedDate,
                    snapshot.ChangeReason,
                    changes));
                previous = snapshot;
            }
        }

        return [.. entries.OrderByDescending(e => e.ChangedDate).ThenByDescending(e => e.Id)];
    }

    private static string EndText(DateOnly end) => end == AssignmentDetails.OpenEnd ? "Open-ended" : AssignmentRules.Date(end);
}
