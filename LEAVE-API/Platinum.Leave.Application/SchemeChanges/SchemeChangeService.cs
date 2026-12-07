using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.SchemeChanges;

/// <summary>
/// Leave Management › Employee Leave Schemes › Change Scheme (employment-change design §4): capture, preview, submit
/// and cancel scheme changes (SC-{Id}). Saving a draft checks everything except lodged leave on ending types, which
/// blocks submission; submission routes it through approval transaction type 7; final approval posts it
/// (<see cref="SchemeChangePostingHandler"/>). Drafts and pending changes are cancelled only by their capturer (a
/// pending one until a level is approved); an approved change is never cancelled.
/// </summary>
public sealed class SchemeChangeService(
    ISchemeChangeRepository changes,
    SchemeChangeChecks checks,
    SchemeChangeClosingService closing,
    ApprovalEngine engine,
    IApprovalRepository approvals,
    Configuration.LeaveTypes.ILeaveTypeRepository leaveTypes,
    IUserDirectory users,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const int CancellationReasonMaxLength = ApprovalEngine.CancellationReasonMaxLength;

    private const string ChangedMessage = "This scheme change was changed by someone else after you opened it. Reload it, then make your change again.";

    private static readonly SchemeChangeDetails Empty = new(null, null, null, null, null);

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public static ApprovalSubjectRef SubjectOf(int id) => new(ApprovalTransactionType.SchemeChange, id);

    // ---- read ---------------------------------------------------------------------------------------------------------

    public Task<IReadOnlyList<SchemeChangeSummary>> ListAsync(int? employeeId, CancellationToken cancellationToken) =>
        changes.SearchAsync(employeeId, cancellationToken);

    /// <summary>The impact of a proposed change (nothing is saved); <paramref name="changeId"/> when editing a draft.</summary>
    public async Task<SchemeChangeImpact?> PreviewAsync(int employeeId, SchemeChangeDetails details, int? changeId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var evaluation = await checks.EvaluateAsync(employeeId, details, changeId, includeBlocking: true, cancellationToken);
        return evaluation.Employee is null ? null : await ImpactAsync(evaluation, details.EffectiveDate, changeId, posted: false, cancellationToken);
    }

    /// <summary>What a new change for the employee starts from: their current assignment and no proposal yet.</summary>
    public async Task<SchemeChangeImpact?> StartAsync(int employeeId, CancellationToken cancellationToken) =>
        await PreviewAsync(employeeId, Empty, null, cancellationToken);

    public async Task<SchemeChangeDetail?> GetAsync(int id, CancellationToken cancellationToken)
    {
        var change = await changes.GetAsync(id, cancellationToken);
        if (change is null)
        {
            return null;
        }

        SchemeChangeImpact impact;
        var evaluation = await checks.EvaluateAsync(change.EmployeeId, change.Details, change.Id, includeBlocking: change.IsOpen, cancellationToken);
        if (change.Status == LeaveRequestStatus.Approved)
        {
            // An approved change no longer passes the "replaces the current assignment" checks: show what it decided.
            impact = await ApprovedImpactAsync(change, evaluation, cancellationToken);
        }
        else
        {
            impact = await ImpactAsync(evaluation, change.EffectiveDate, change.Id, posted: false, cancellationToken);
        }

        var employee = evaluation.Employee;
        var names = await users.GetDisplayNamesAsync([change.CreatedBy], cancellationToken);
        var run = change.Status == LeaveRequestStatus.Submitted
            ? (await approvals.GetRoundsAsync(SubjectOf(change.Id), cancellationToken)).FirstOrDefault(r => r.IsPending)
            : null;
        var mine = change.CreatedBy == currentUser.UserId;
        return new SchemeChangeDetail(
            change,
            employee?.EmpCode,
            employee?.FullName ?? $"Employee {change.EmployeeId}",
            change.ToLeaveSchemeId is int schemeId ? evaluation.Data.Schemes.FirstOrDefault(s => s.Id == schemeId)?.Description : null,
            impact,
            names.GetValueOrDefault(change.CreatedBy),
            MayEdit: change.IsDraft,
            MaySubmit: change.IsDraft,
            MayCancel: change.IsDraft ? mine : ApprovalEngine.MayCancelPending(run, change.CreatedBy, currentUser.UserId));
    }

    public async Task<IReadOnlyList<SchemeChangeHistory>?> GetHistoryAsync(int id, CancellationToken cancellationToken) =>
        await changes.GetAsync(id, cancellationToken) is null ? null : await changes.GetHistoryAsync(id, cancellationToken);

    // ---- write ------------------------------------------------------------------------------------------------------

    public async Task<OperationResult<SchemeChange>> CreateAsync(int employeeId, SchemeChangeDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        return await SafelyAsync(() => changes.ExecuteInTransactionAsync(async () =>
        {
            var evaluation = await checks.EvaluateAsync(employeeId, details, null, includeBlocking: false, cancellationToken);
            if (Refusal(evaluation) is { } refused)
            {
                return refused;
            }

            var now = UtcNowToTheSecond();
            var change = SchemeChange.CreateDraft(employeeId, evaluation.From!.Id, details, evaluation.Decisions, currentUser.UserId, now);
            await changes.InsertAsync(change, cancellationToken);
            await changes.AddHistoryAsync(History(change, SchemeChangeChangeType.Created, evaluation, null, now), cancellationToken);
            return OperationResult.Succeeded(change);
        }, cancellationToken));
    }

    public async Task<OperationResult<SchemeChange>> UpdateAsync(int id, long version, SchemeChangeDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        return await SafelyAsync(() => changes.ExecuteInTransactionAsync(async () =>
        {
            var current = await changes.GetAsync(id, cancellationToken);
            if (Target(current, version, draftOnly: true) is { } problem)
            {
                return problem;
            }

            var evaluation = await checks.EvaluateAsync(current!.EmployeeId, details, id, includeBlocking: false, cancellationToken);
            if (Refusal(evaluation) is { } refused)
            {
                return refused;
            }

            var now = UtcNowToTheSecond();
            var updated = current.WithDraftChanges(evaluation.From!.Id, details, evaluation.Decisions, currentUser.UserId, now);
            if (!await changes.TryUpdateAsync(updated, current, cancellationToken))
            {
                return OperationResult.Conflict<SchemeChange>(ChangedMessage);
            }

            await changes.AddHistoryAsync(History(updated, SchemeChangeChangeType.Updated, evaluation, null, now), cancellationToken);
            return OperationResult.Succeeded(updated);
        }, cancellationToken));
    }

    /// <summary>Checks everything again (lodged leave on ending types now blocks) and starts the approval run.</summary>
    public async Task<OperationResult<SchemeChange>> SubmitAsync(int id, long version, CancellationToken cancellationToken)
    {
        var current = await changes.GetAsync(id, cancellationToken);
        if (Target(current, version, draftOnly: true) is { } problem)
        {
            return problem;
        }

        return await SafelyAsync(() => engine.RunSubmissionAsync(current!.EmployeeId, async () =>
        {
            var fresh = await changes.GetAsync(id, cancellationToken);
            if (Target(fresh, version, draftOnly: true) is { } changed)
            {
                return changed;
            }

            var evaluation = await checks.EvaluateAsync(fresh!.EmployeeId, fresh.Details, id, includeBlocking: true, cancellationToken);
            if (Refusal(evaluation) is { } refused)
            {
                return refused;
            }

            if (evaluation.From!.Id != fresh.FromAssignmentId || !evaluation.Decisions.SequenceEqual(fresh.Decisions))
            {
                // The assignments or the Leave Types changed since the draft was saved: store what will be submitted.
                var now = UtcNowToTheSecond();
                var refreshed = fresh.WithDraftChanges(evaluation.From.Id, fresh.Details, evaluation.Decisions, currentUser.UserId, now);
                if (!await changes.TryUpdateAsync(refreshed, fresh, cancellationToken))
                {
                    return OperationResult.Conflict<SchemeChange>(ChangedMessage);
                }

                await changes.AddHistoryAsync(History(refreshed, SchemeChangeChangeType.Updated, evaluation, "Recalculated at submission.", now), cancellationToken);
            }

            var submitted = await engine.SubmitAsync(SubjectOf(id), cancellationToken);
            return submitted.Status == OperationStatus.Succeeded
                ? OperationResult.Succeeded((await changes.GetAsync(id, cancellationToken))!)
                : new OperationResult<SchemeChange>(submitted.Status, null, submitted.Errors, submitted.Message);
        }, cancellationToken));
    }

    /// <summary>Cancels a draft (its capturer) or a pending change (its capturer, until a level is approved).</summary>
    public async Task<OperationResult<SchemeChange>> CancelAsync(int id, long version, string? reason, CancellationToken cancellationToken)
    {
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmed is null)
        {
            return OperationResult.Invalid<SchemeChange>("CancellationReason", "A reason for the cancellation is required.");
        }

        if (trimmed.Length > CancellationReasonMaxLength)
        {
            return OperationResult.Invalid<SchemeChange>("CancellationReason", $"The reason cannot be longer than {CancellationReasonMaxLength} characters.");
        }

        var current = await changes.GetAsync(id, cancellationToken);
        if (Target(current, version, draftOnly: false) is { } problem)
        {
            return problem;
        }

        if (!current!.IsOpen)
        {
            return OperationResult.Conflict<SchemeChange>("Only a draft or pending scheme change can be cancelled. An approved one is undone with a new scheme change.");
        }

        if (current.Status == LeaveRequestStatus.Submitted)
        {
            var result = await engine.CancelPendingAsync(SubjectOf(id), trimmed, cancellationToken);
            return result.Status == OperationStatus.Succeeded
                ? OperationResult.Succeeded((await changes.GetAsync(id, cancellationToken))!)
                : new OperationResult<SchemeChange>(result.Status, null, result.Errors, result.Message);
        }

        if (current.CreatedBy != currentUser.UserId)
        {
            return OperationResult.Forbidden<SchemeChange>("Only the person who captured this scheme change can cancel it.");
        }

        return await SafelyAsync(() => changes.ExecuteInTransactionAsync(async () =>
        {
            var now = UtcNowToTheSecond();
            var cancelled = current.Cancelled(trimmed, currentUser.UserId, now);
            if (!await changes.TryUpdateAsync(cancelled, current, cancellationToken))
            {
                return OperationResult.Conflict<SchemeChange>(ChangedMessage);
            }

            await changes.AddHistoryAsync(SchemeChangeHistory.Capture(cancelled, SchemeChangeChangeType.Cancelled, null, trimmed, currentUser.UserId, now), cancellationToken);
            return OperationResult.Succeeded(cancelled);
        }, cancellationToken));
    }

    // ---- impact -----------------------------------------------------------------------------------------------------

    private async Task<SchemeChangeImpact> ImpactAsync(SchemeChangeEvaluation evaluation, DateOnly? effective, int? changeId, bool posted, CancellationToken cancellationToken)
    {
        var from = evaluation.From;
        var schemes = evaluation.Data.Schemes.ToDictionary(s => s.Id);
        IReadOnlyList<SchemeChangeClosing> closings = [];
        if (effective is DateOnly date && evaluation.Decisions.Count > 0 && evaluation.Errors.All(e => !e.Field.StartsWith("Decisions", StringComparison.Ordinal)))
        {
            closings = await closing.EstimateAsync(evaluation.Employee!.Id, changeId, date, evaluation.Decisions, cancellationToken);
        }

        return new SchemeChangeImpact(
            evaluation.Employee!.Id,
            from?.Id,
            from?.AssignmentType,
            from?.LeaveSchemeId,
            from?.LeaveSchemeId is int id ? schemes.GetValueOrDefault(id)?.Description : null,
            from?.StartDate,
            TypeViews(evaluation.Groups, evaluation.Decisions, closings, posted),
            evaluation.Blocking,
            evaluation.Errors,
            Estimated: !posted);
    }

    /// <summary>An approved change: its decisions, with the posted closing lines (estimated until the effective date).</summary>
    private async Task<SchemeChangeImpact> ApprovedImpactAsync(SchemeChange change, SchemeChangeEvaluation evaluation, CancellationToken cancellationToken)
    {
        var lines = await changes.GetCurrentLinesAsync(change.Id, cancellationToken);
        var posted = lines.Count > 0 || change.EffectiveDate <= Today;
        IReadOnlyList<SchemeChangeClosing> closings = posted
            ? [.. lines.Select(l => l.Closing)]
            : await closing.EstimateAsync(change.EmployeeId, change.Id, change.EffectiveDate, change.Decisions, cancellationToken);
        var groups = new List<SchemeChangeTypeImpact>();
        foreach (var decision in change.Decisions)
        {
            if (await leaveTypes.GetAsync(decision.LeaveTypeId, cancellationToken) is { } type)
            {
                groups.Add(new SchemeChangeTypeImpact(type, decision.TypeGroup));
            }
        }

        foreach (var targetId in change.Decisions.Where(d => d.TargetLeaveTypeId is not null).Select(d => d.TargetLeaveTypeId!.Value).Distinct())
        {
            if (groups.All(g => g.LeaveType.Id != targetId) && await leaveTypes.GetAsync(targetId, cancellationToken) is { } target)
            {
                groups.Add(new SchemeChangeTypeImpact(target, SchemeChangeTypeGroup.Continuing));
            }
        }

        var schemes = evaluation.Data.Schemes.ToDictionary(s => s.Id);
        var replaced = evaluation.Data.Assignments.FirstOrDefault(a => a.Id == change.FromAssignmentId);
        return new SchemeChangeImpact(
            change.EmployeeId,
            replaced?.Id,
            replaced?.AssignmentType,
            replaced?.LeaveSchemeId,
            replaced?.LeaveSchemeId is int id ? schemes.GetValueOrDefault(id)?.Description : null,
            replaced?.StartDate,
            TypeViews(groups, change.Decisions, closings, posted && lines.Count > 0),
            [],
            [],
            Estimated: !(posted && lines.Count > 0));
    }

    private static IReadOnlyList<SchemeChangeTypeView> TypeViews(
        IReadOnlyList<SchemeChangeTypeImpact> groups,
        IReadOnlyList<SchemeChangeDecision> decisions,
        IReadOnlyList<SchemeChangeClosing> closings,
        bool posted)
    {
        var byType = decisions.ToDictionary(d => d.LeaveTypeId);
        var types = groups.ToDictionary(g => g.LeaveType.Id, g => g.LeaveType);
        var newEntitlement = groups.Where(g => g.Group != SchemeChangeTypeGroup.Ending).Select(g => g.LeaveType).ToList();
        return [.. groups.Select(g =>
        {
            var type = g.LeaveType;
            var decision = byType.GetValueOrDefault(type.Id);
            var rules = type.Rules.ToDictionary(r => r.Id);
            var balances = g.Group == SchemeChangeTypeGroup.Ending
                ? closings.Where(c => c.LeaveTypeId == type.Id)
                    .Select(c => new SchemeChangeRuleBalance(c.LeaveTypeRuleId, rules.GetValueOrDefault(c.LeaveTypeRuleId)?.Description ?? $"Rule {c.LeaveTypeRuleId}", c.Balance, c.Outcome, posted))
                    .ToList()
                : [];
            var targets = g.Group == SchemeChangeTypeGroup.Ending
                ? newEntitlement.Where(t => t.Id != type.Id && SchemeChangeCalculator.CanTransfer(type, t)).Select(t => t.Id).ToList()
                : [];
            return new SchemeChangeTypeView(
                type.Id,
                type.Description,
                type.BalanceUnit,
                g.Group,
                decision?.Action,
                decision?.TargetLeaveTypeId,
                decision?.TargetLeaveTypeId is int target ? types.GetValueOrDefault(target)?.Description : null,
                decision?.CycleStartDate,
                type.CycleStartBasis == CycleStartBasis.EmployeeStartDate,
                balances,
                targets);
        })];
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private SchemeChangeHistory History(SchemeChange change, SchemeChangeChangeType type, SchemeChangeEvaluation evaluation, string? reason, DateTime now) =>
        SchemeChangeHistory.Capture(change, type,
            SchemeChangeHistory.Summarise(change.Decisions, evaluation.Groups.ToDictionary(g => g.LeaveType.Id, g => g.LeaveType.Description)),
            reason, currentUser.UserId, now);

    private static OperationResult<SchemeChange>? Refusal(SchemeChangeEvaluation evaluation) =>
        evaluation.Employee is null
            ? OperationResult.NotFound<SchemeChange>("The employee no longer exists.")
            : evaluation.IsValid ? null : OperationResult.Invalid<SchemeChange>(evaluation.Errors);

    private static OperationResult<SchemeChange>? Target(SchemeChange? change, long version, bool draftOnly)
    {
        if (change is null)
        {
            return OperationResult.NotFound<SchemeChange>("The scheme change does not exist.");
        }

        if (change.Version != version)
        {
            return OperationResult.Conflict<SchemeChange>(ChangedMessage);
        }

        return draftOnly && !change.IsDraft
            ? OperationResult.Conflict<SchemeChange>("Only a draft scheme change can be changed or submitted.")
            : null;
    }

    private static async Task<OperationResult<SchemeChange>> SafelyAsync(Func<Task<OperationResult<SchemeChange>>> work)
    {
        try
        {
            return await work();
        }
        catch (UniqueConstraintViolationException)
        {
            return OperationResult.Conflict<SchemeChange>("The employee already has an open scheme change. Reload the employee to see it.");
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<SchemeChange>(ChangedMessage);
        }
    }

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
