using System.Globalization;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Domain.ApprovalRouting;

/// <summary>Why an action was refused.</summary>
public enum ApprovalRefusal
{
    /// <summary>The user may not do this (not a holder of the level's positions, their own transaction, ...).</summary>
    NotAllowed,

    /// <summary>Missing or invalid input (e.g. a decline without a reason).</summary>
    Invalid,

    /// <summary>The run is not in a state that allows it (already decided, level not actionable, approved by someone).</summary>
    Conflict,
}

/// <summary>The result of an action: refused (nothing changed), or applied (the instance and its new events changed).</summary>
public sealed record ApprovalActionResult(ApprovalRefusal? Refusal, string? Message, bool Changed)
{
    public bool Succeeded => Refusal is null;

    public static ApprovalActionResult Done(bool changed = true) => new(null, null, changed);

    public static ApprovalActionResult Refused(ApprovalRefusal refusal, string message) => new(refusal, message, false);
}

/// <summary>The position through which a user may cancel an approved transaction.</summary>
public sealed record ApprovedCancellationAuthority(int PositionId, bool IsActing, bool IsMasterApprover);

/// <summary>Who acts: the signed-in user and the employee linked to them (null when they are not an employee).</summary>
public sealed record ApprovalActor(int UserId, int? EmployeeId);

/// <summary>
/// The one approval engine for all five transaction types: submission routing, level activation with the requester
/// rule, approve / decline, Master Approver override, cancellation, supersession and retries of unresolved steps.
/// Rules (docs/approval-engine-design.md):
/// <list type="bullet">
/// <item>Positions are fixed when a step is routed; holders (an active acting employee instead of the incumbent) are
/// evaluated on the action date.</item>
/// <item>When a level becomes current: no eligible holder → routing exception (never a skip); the requester is the only
/// eligible holder → the level is skipped automatically; otherwise it waits for an independent holder.</item>
/// <item>Every level skipped for the requester → approved automatically (no independent approval).</item>
/// <item>The requester can never action their own transaction, not even as Master Approver.</item>
/// <item>Only Unresolved steps are retried; routed positions are never changed.</item>
/// </list>
/// Every successful action increments <see cref="ApprovalInstance.Version"/>; the caller saves only over the version read.
/// </summary>
public sealed class ApprovalRun
{
    private readonly IApprovalRoutingData data;
    private readonly DateTime now;
    private readonly Guid changeSetId = Guid.NewGuid();

    private ApprovalRun(ApprovalInstance instance, IApprovalRoutingData data, DateTime now)
    {
        Instance = instance;
        this.data = data;
        this.now = now;
    }

    public ApprovalInstance Instance { get; }

    public static ApprovalRun For(ApprovalInstance instance, IApprovalRoutingData data, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(data);
        return new(instance, data, now);
    }

    /// <summary>
    /// Starts a run for a submitted transaction: snapshots the method (and workflow), routes every level, then
    /// activates level 1 (which may skip levels for the requester or finish the run automatically).
    /// </summary>
    /// <param name="roundNo">1, or the next round when an edited transaction is resubmitted.</param>
    /// <param name="employeeId">The transaction's employee; for a bulk upload batch, the uploader's employee (or null).</param>
    /// <param name="previousTransactionStatus">Draft for a first submission, Submitted for a resubmission.</param>
    public static (ApprovalRun? Run, string? Error) Submit(
        ApprovalSubjectRef subject,
        short roundNo,
        int? employeeId,
        ApprovalSetup? setup,
        IApprovalRoutingData data,
        int submittedBy,
        LeaveRequestStatus previousTransactionStatus,
        DateTime now)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(data);

        var label = ApprovalTransactionTypes.Label(subject.TransactionType);
        if (setup is null)
        {
            return (null, $"{label} has no approval method, so it cannot be submitted. Choose one under Leave Approvals › Setup.");
        }

        // A batch has no single employee: the Configured method with the default workflow only.
        if (subject.IsBatch && setup.Method != ApprovalMethod.Configured)
        {
            return (null, $"{label} must use the Configured approval method. Change it under Leave Approvals › Setup.");
        }

        var placement = subject.IsBatch || employeeId is not int employee ? null : data.PlacementOf(employee);
        ResolvedWorkflow? workflow = null;
        if (setup.Method == ApprovalMethod.Configured && (placement is not null || subject.IsBatch))
        {
            workflow = data.WorkflowFor(subject.TransactionType, placement?.DepartmentId, placement?.DivisionId);
            if (workflow is null || workflow.Levels.Count == 0)
            {
                return (null, subject.IsBatch
                    ? $"There is no active default {label} approval workflow, so the file cannot be submitted. Set one up under Leave Approvals › Approval Workflows."
                    : $"No active approval workflow applies to this {label} transaction (the default workflow is missing).");
            }
        }

        var instance = ApprovalInstance.Create(subject, roundNo, employeeId, setup.Method, setup.OrganogramLevels, data.Today, submittedBy, now);
        var run = new ApprovalRun(instance, data, now);
        if (placement is not null)
        {
            instance.SetEmployeePosition(placement.PositionId, placement.DepartmentId, placement.DivisionId);
        }

        run.Record(null, ApprovalEventType.Submitted, new EventActor(submittedBy, null, null, false, false),
                detail: setup.Method == ApprovalMethod.Configured
                    ? workflow is null ? "Configured Approval Workflow (not yet chosen: the employee has no position)." : $"Configured Approval Workflow \"{workflow.Workflow.Name}\" ({workflow.Match} match)."
                    : $"Organogram Approval Workflow, {setup.OrganogramLevels} level(s).")
            .WithInstanceStatus(null, ApprovalInstanceStatus.Pending)
            .WithTransactionStatus((byte)previousTransactionStatus, (byte)LeaveRequestStatus.Submitted);

        if (setup.Method == ApprovalMethod.Configured)
        {
            if (workflow is null)
            {
                var step = instance.AddStep(1, ApprovalStepRole.WorkflowLevel);
                run.Unresolved(step, RoutingExceptionCode.EmployeeHasNoPosition, "The employee has no position, so no workflow can be chosen.");
            }
            else
            {
                run.RouteConfigured(workflow, byRetry: false);
            }
        }
        else
        {
            run.RouteOrganogram(placement, byRetry: false);
        }

        run.ActivateFrom(1, completedBy: null);
        return (run, null);
    }

    /// <summary>Approve the current level as a holder of one of its positions.</summary>
    public ApprovalActionResult Approve(ApprovalActor actor, string? comment)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var check = CheckActionable(actor, out var step, out var held);
        if (check is not null)
        {
            return check;
        }

        step!.Approve(actor.UserId, actor.EmployeeId!.Value, held!.Value.PositionId, held.Value.IsActing, comment, now);
        Instance.Touch();
        Record(step, ApprovalEventType.LevelApproved, Actor(actor, held.Value.PositionId, held.Value.IsActing, false), positionIds: [held.Value.PositionId], comment: comment);
        ActivateFrom((byte)(step.LevelNo + 1), completedBy: actor.UserId);
        return ApprovalActionResult.Done();
    }

    /// <summary>Decline as a holder of the current level: the run and the transaction stop (Declined).</summary>
    public ApprovalActionResult Decline(ApprovalActor actor, string? reason)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Invalid, "A reason is required to decline.");
        }

        var check = CheckActionable(actor, out var step, out var held);
        if (check is not null)
        {
            return check;
        }

        step!.Decline(actor.UserId, actor.EmployeeId!.Value, held!.Value.PositionId, held.Value.IsActing, reason, now);
        WithdrawOpenSteps();
        Instance.Touch();
        Instance.Finish(ApprovalInstanceStatus.Declined, ApprovalOutcome.Declined, actor.UserId, now);
        Record(step, ApprovalEventType.Declined, Actor(actor, held.Value.PositionId, held.Value.IsActing, false), positionIds: [held.Value.PositionId], comment: reason)
            .WithInstanceStatus(ApprovalInstanceStatus.Pending, ApprovalInstanceStatus.Declined)
            .WithTransactionStatus((byte)LeaveRequestStatus.Submitted, (byte)LeaveRequestStatus.Declined);
        return ApprovalActionResult.Done();
    }

    /// <summary>Master Approver override: completed levels stay, every open level is skipped, the run is approved.</summary>
    public ApprovalActionResult OverrideApprove(ApprovalActor actor, string? reason)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var check = CheckMasterApprover(actor, "approve", out var masterPosition, out var acting);
        if (check is not null)
        {
            return check;
        }

        var eventActor = Actor(actor, masterPosition, acting, true);
        var current = Instance.CurrentStep;
        Record(current, ApprovalEventType.MasterApproverApproved, eventActor, positionIds: [masterPosition], comment: reason);
        foreach (var step in Instance.Steps.Where(s => s.IsOpen).OrderBy(s => s.LevelNo))
        {
            step.Skip(ApprovalStepStatus.SkippedByOverride, now);
            Record(step, ApprovalEventType.SkippedByOverride, eventActor, positionIds: step.Positions.Select(p => p.PositionId));
        }

        Instance.Touch();
        Instance.Finish(ApprovalInstanceStatus.Approved, ApprovalOutcome.ApprovedByMasterApprover, actor.UserId, now);
        Record(null, ApprovalEventType.TransactionApproved, eventActor, detail: "Approved by the Leave Master Approver (override).", comment: reason)
            .WithInstanceStatus(ApprovalInstanceStatus.Pending, ApprovalInstanceStatus.Approved)
            .WithTransactionStatus((byte)LeaveRequestStatus.Submitted, (byte)LeaveRequestStatus.Approved);
        return ApprovalActionResult.Done();
    }

    /// <summary>Master Approver decline at any level (a reason is required).</summary>
    public ApprovalActionResult OverrideDecline(ApprovalActor actor, string? reason)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Invalid, "A reason is required to decline.");
        }

        var check = CheckMasterApprover(actor, "decline", out var masterPosition, out var acting);
        if (check is not null)
        {
            return check;
        }

        var current = Instance.CurrentStep!;
        current.Decline(actor.UserId, actor.EmployeeId!.Value, masterPosition, acting, reason, now);
        WithdrawOpenSteps();
        Instance.Touch();
        Instance.Finish(ApprovalInstanceStatus.Declined, ApprovalOutcome.DeclinedByMasterApprover, actor.UserId, now);
        Record(current, ApprovalEventType.MasterApproverDeclined, Actor(actor, masterPosition, acting, true), positionIds: [masterPosition], comment: reason)
            .WithInstanceStatus(ApprovalInstanceStatus.Pending, ApprovalInstanceStatus.Declined)
            .WithTransactionStatus((byte)LeaveRequestStatus.Submitted, (byte)LeaveRequestStatus.Declined);
        return ApprovalActionResult.Done();
    }

    /// <summary>
    /// Cancels the pending run (the caller has checked the user may cancel this transaction). Open levels are
    /// withdrawn; history stays.
    /// </summary>
    public ApprovalActionResult Cancel(ApprovalActor actor, string? reason)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Invalid, "A reason is required to cancel.");
        }

        if (!Instance.IsPending)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Conflict, "Only a pending transaction can be cancelled here.");
        }

        WithdrawOpenSteps();
        Instance.Touch();
        Instance.Finish(ApprovalInstanceStatus.Cancelled, null, actor.UserId, now);
        Record(null, ApprovalEventType.Cancelled, new EventActor(actor.UserId, actor.EmployeeId, null, false, false), comment: reason)
            .WithInstanceStatus(ApprovalInstanceStatus.Pending, ApprovalInstanceStatus.Cancelled)
            .WithTransactionStatus((byte)LeaveRequestStatus.Submitted, (byte)LeaveRequestStatus.Cancelled);
        return ApprovalActionResult.Done();
    }

    /// <summary>
    /// Supersedes the run because the transaction is edited and resubmitted; allowed only before the first human
    /// approval. The caller then submits the next round in the same database transaction.
    /// </summary>
    public ApprovalActionResult Supersede(ApprovalActor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!Instance.IsPending)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Conflict, "Only a pending transaction can be edited.");
        }

        if (Instance.HasHumanApproval)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Conflict, "This transaction has already been approved at a level, so it can no longer be edited.");
        }

        WithdrawOpenSteps();
        Instance.Touch();
        Instance.Finish(ApprovalInstanceStatus.Superseded, null, actor.UserId, now);
        Record(null, ApprovalEventType.Superseded, new EventActor(actor.UserId, actor.EmployeeId, null, false, false),
                detail: $"Edited and resubmitted: round {Instance.RoundNo.ToString(CultureInfo.InvariantCulture)} replaced by round {(Instance.RoundNo + 1).ToString(CultureInfo.InvariantCulture)}.")
            .WithInstanceStatus(ApprovalInstanceStatus.Pending, ApprovalInstanceStatus.Superseded)
            .WithTransactionStatus((byte)LeaveRequestStatus.Submitted, (byte)LeaveRequestStatus.Submitted);
        return ApprovalActionResult.Done();
    }

    /// <summary>
    /// Retries the unresolved steps with today's configuration. Routed steps are never changed. Returns Changed when
    /// anything was routed, activated or finished (the caller then saves over the version read); a step that is still
    /// unresolved for the same reason only gets its LastRoutingAttempt updated.
    /// </summary>
    public ApprovalActionResult Retry()
    {
        if (!Instance.IsPending)
        {
            return ApprovalActionResult.Done(changed: false);
        }

        var versionBefore = Instance.Version;
        var eventsBefore = Instance.NewEvents.Count;

        if (Instance.Method == ApprovalMethod.Configured && Instance.WorkflowId is null)
        {
            RetryConfiguredWithoutWorkflow();
        }
        else if (Instance.Method == ApprovalMethod.Organogram)
        {
            var placement = Instance.EmployeePositionId is null && Instance.EmployeeId is int employee ? data.PlacementOf(employee) : null;
            RouteOrganogram(placement, byRetry: true);
        }

        if (Instance.CurrentStep is { } current && (current.Status == ApprovalStepStatus.Unresolved || current.Status == ApprovalStepStatus.Waiting) && current.IsRouted)
        {
            ActivateFrom(current.LevelNo, completedBy: null);
        }

        var changed = Instance.NewEvents.Count > eventsBefore || Instance.Version != versionBefore;
        if (changed && Instance.Version == versionBefore)
        {
            Instance.Touch();
        }

        return ApprovalActionResult.Done(changed);
    }

    /// <summary>
    /// The position through which <paramref name="employeeId"/> may action <paramref name="step"/> today, or null.
    /// The requester never may.
    /// </summary>
    public static (int PositionId, bool IsActing)? AuthorityOver(ApprovalInstance instance, ApprovalStep step, int employeeId, IApprovalRoutingData data)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(data);
        if (employeeId == instance.RequesterEmployeeId)
        {
            return null;
        }

        foreach (var position in step.Positions.OrderBy(p => p.PositionId))
        {
            var holder = data.HolderOf(position.PositionId, data.Today);
            if (holder.EmployeeId == employeeId)
            {
                return (position.PositionId, holder.IsActing);
            }
        }

        return null;
    }

    /// <summary>
    /// Who may cancel an APPROVED transaction (agreed 2026-10-29): a holder today of a position of the approved run's final
    /// level (the positions stored when it was routed, so later configuration changes do not move it), or the holder of
    /// the Leave Master Approver position. Never the employee. Null when <paramref name="employeeId"/> may not.
    /// </summary>
    public static ApprovedCancellationAuthority? CancellationAuthority(ApprovalInstance instance, int employeeId, IApprovalRoutingData data)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(data);
        if (instance.Status != ApprovalInstanceStatus.Approved || employeeId == instance.RequesterEmployeeId)
        {
            return null;
        }

        if (instance.StepAt(instance.LevelCount) is { } finalLevel)
        {
            foreach (var position in finalLevel.Positions.OrderBy(p => p.PositionId))
            {
                var holder = data.HolderOf(position.PositionId, data.Today);
                if (holder.EmployeeId == employeeId)
                {
                    return new ApprovedCancellationAuthority(position.PositionId, holder.IsActing, IsMasterApprover: false);
                }
            }
        }

        if (data.MasterApproverPositionId is int master && data.HolderOf(master, data.Today) is { EmployeeId: int holderId } masterHolder && holderId == employeeId)
        {
            return new ApprovedCancellationAuthority(master, masterHolder.IsActing, IsMasterApprover: true);
        }

        return null;
    }

    // ---- routing -------------------------------------------------------------------------------------------------

    private void RouteConfigured(ResolvedWorkflow workflow, bool byRetry)
    {
        Instance.SetWorkflow(workflow.Workflow, workflow.Match);
        foreach (var level in workflow.Levels.OrderBy(l => l.LevelNo))
        {
            var step = Instance.StepAt(level.LevelNo) ?? Instance.AddStep(level.LevelNo, ApprovalStepRole.WorkflowLevel);
            step.AssignPositions(level.PositionIds.Select(id => (id, data.DescriptionOf(id))), byRetry, now);
            Record(step, ApprovalEventType.PositionsAssigned, null, positionIds: level.PositionIds,
                detail: $"Level {level.LevelNo}: {string.Join("; ", level.PositionIds.Select(id => OrganogramRouter.Name(data, id)))}.");
        }
    }

    private void RetryConfiguredWithoutWorkflow()
    {
        var step = Instance.StepAt(1)!;
        var placement = Instance.EmployeeId is int employee ? data.PlacementOf(employee) : null;
        if (placement is null)
        {
            StillUnresolved(step, RoutingExceptionCode.EmployeeHasNoPosition, "The employee has no position, so no workflow can be chosen.");
            return;
        }

        var workflow = data.WorkflowFor(Instance.TransactionType, placement.DepartmentId, placement.DivisionId);
        if (workflow is null || workflow.Levels.Count == 0)
        {
            StillUnresolved(step, RoutingExceptionCode.EmployeeHasNoPosition,
                "The employee now has a position, but no active workflow applies to it (the default workflow is missing).");
            return;
        }

        Instance.SetEmployeePosition(placement.PositionId, placement.DepartmentId, placement.DivisionId);
        RouteConfigured(workflow, byRetry: true);
    }

    /// <summary>Routes the organogram steps that are not routed yet (at submission: create them first).</summary>
    private void RouteOrganogram(EmployeePlacement? placement, bool byRetry)
    {
        var levels = Instance.OrganogramLevels ?? 1;
        if (!byRetry)
        {
            Instance.AddStep(1, ApprovalStepRole.LeaveRecommender);
            if (levels == 2)
            {
                Instance.AddStep(2, ApprovalStepRole.LeaveApprover);
            }
        }
        else if (placement is not null && Instance.EmployeePositionId is null)
        {
            Instance.SetEmployeePosition(placement.PositionId, placement.DepartmentId, placement.DivisionId);
        }

        // Routing at submission uses the hierarchy as at the submission date; a retry uses today's.
        var date = byRetry ? data.Today : Instance.HierarchyDate;
        foreach (var step in Instance.Steps.OrderBy(s => s.LevelNo).Where(s => !s.IsRouted && s.Status is ApprovalStepStatus.Waiting or ApprovalStepStatus.Unresolved))
        {
            int? start = step.LevelNo == 1
                ? Instance.EmployeePositionId
                : Instance.StepAt(step.LevelNo - 1) is { IsRouted: true } previous ? previous.Positions[0].PositionId : null;
            if (start is null)
            {
                var (code, message) = step.LevelNo == 1
                    ? (RoutingExceptionCode.EmployeeHasNoPosition, "The employee has no position, so there is no hierarchy to follow.")
                    : (RoutingExceptionCode.WaitingForPreviousLevel, $"Level {step.LevelNo} is found above level {step.LevelNo - 1}, which is not routed yet.");
                if (byRetry) StillUnresolved(step, code, message); else Unresolved(step, code, message);
                continue;
            }

            step.SetSearchFrom(start.Value);
            var route = OrganogramRouter.Find(data, start.Value, step.RequiredRole, date);
            if (route.Found)
            {
                step.AssignPositions([(route.PositionId!.Value, data.DescriptionOf(route.PositionId.Value))], byRetry, now);
                Record(step, ApprovalEventType.PositionsAssigned, null, positionIds: [route.PositionId.Value],
                    detail: route.PassedOver.Count == 0 ? route.Message : $"{route.Message} Passed over: {string.Join("; ", route.PassedOver)}.");
            }
            else if (byRetry)
            {
                StillUnresolved(step, route.Code!.Value, route.Message);
            }
            else
            {
                Unresolved(step, route.Code!.Value, route.Message);
            }
        }
    }

    // ---- activation ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Makes <paramref name="levelNo"/> the current level and applies the requester rule, moving on while levels are
    /// skipped; finishes the run (approved) when no level is left.
    /// </summary>
    private void ActivateFrom(byte levelNo, int? completedBy)
    {
        for (var level = levelNo; level <= Instance.LevelCount; level++)
        {
            var step = Instance.StepAt(level)!;
            Instance.MoveTo(level);
            if (!step.IsRouted)
            {
                return; // Unresolved: stays the current level with its routing exception.
            }

            var holders = step.Positions
                .Select(p => (p.PositionId, Holder: data.HolderOf(p.PositionId, data.Today)))
                .ToList();
            var eligible = holders.Where(h => h.Holder.EmployeeId is not null).Select(h => h.Holder.EmployeeId!.Value).Distinct().ToList();
            if (eligible.Count == 0)
            {
                var message = $"No eligible holder: {string.Join("; ", holders.Select(h => $"{OrganogramRouter.Name(data, h.PositionId)} is {(h.Holder.IsAmbiguous ? "held by more than one acting appointment" : "vacant")}"))}.";
                if (step.Status == ApprovalStepStatus.Unresolved && step.ExceptionCode == RoutingExceptionCode.NoEligibleHolder && step.ExceptionMessage == message)
                {
                    step.NoteRoutingAttempt(now);
                }
                else
                {
                    Unresolved(step, RoutingExceptionCode.NoEligibleHolder, message);
                }

                return;
            }

            if (eligible.Count == 1 && eligible[0] == Instance.RequesterEmployeeId)
            {
                var others = holders.Where(h => h.Holder.EmployeeId != Instance.RequesterEmployeeId).Select(h => OrganogramRouter.Name(data, h.PositionId)).ToList();
                step.MarkActivatedAt(now);
                step.Skip(ApprovalStepStatus.SkippedRequester, now);
                Record(step, ApprovalEventType.SkippedRequester, null, positionIds: step.Positions.Select(p => p.PositionId),
                    detail: "Skipped automatically: the requester was the only eligible approver at this level" +
                            (others.Count == 0 ? "." : $" (no holder: {string.Join("; ", others)})."));
                continue;
            }

            step.Activate(now);
            Record(step, ApprovalEventType.LevelActivated, null, positionIds: step.Positions.Select(p => p.PositionId));
            return;
        }

        var automatic = Instance.Steps.All(s => s.Status == ApprovalStepStatus.SkippedRequester);
        Instance.Finish(ApprovalInstanceStatus.Approved, automatic ? ApprovalOutcome.ApprovedAutomatically : ApprovalOutcome.Approved,
            automatic ? null : completedBy, now);
        Record(null, automatic ? ApprovalEventType.TransactionApprovedAutomatically : ApprovalEventType.TransactionApproved,
                automatic || completedBy is null ? null : new EventActor(completedBy.Value, null, null, false, false),
                detail: automatic
                    ? "Approved automatically: the requester was the only eligible approver at every level; no independent approval took place."
                    : "Final level completed.")
            .WithInstanceStatus(ApprovalInstanceStatus.Pending, ApprovalInstanceStatus.Approved)
            .WithTransactionStatus((byte)LeaveRequestStatus.Submitted, (byte)LeaveRequestStatus.Approved);
    }

    // ---- checks --------------------------------------------------------------------------------------------------

    private ApprovalActionResult? CheckActionable(ApprovalActor actor, out ApprovalStep? step, out (int PositionId, bool IsActing)? held)
    {
        step = null;
        held = null;
        if (!Instance.IsPending)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Conflict, "This transaction has already been decided.");
        }

        if (actor.EmployeeId is null)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, "Your user is not linked to an employee, so you hold no approval position.");
        }

        if (actor.EmployeeId == Instance.RequesterEmployeeId)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, Instance.UploadBatchId is null ? "You cannot approve or decline your own transaction." : "You uploaded this file, so you cannot approve or decline it.");
        }

        step = Instance.CurrentStep;
        if (step is null || step.Status != ApprovalStepStatus.Pending)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Conflict,
                "The current level cannot be actioned: it has a routing exception. Only the Leave Master Approver can decide it.");
        }

        held = AuthorityOver(Instance, step, actor.EmployeeId.Value, data);
        return held is null
            ? ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, "You do not hold a position of the current approval level.")
            : null;
    }

    private ApprovalActionResult? CheckMasterApprover(ApprovalActor actor, string verb, out int masterPosition, out bool acting)
    {
        masterPosition = 0;
        acting = false;
        if (!Instance.IsPending)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.Conflict, "This transaction has already been decided.");
        }

        if (data.MasterApproverPositionId is not int position)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, "No Leave Master Approver position is set.");
        }

        var holder = data.HolderOf(position, data.Today);
        if (actor.EmployeeId is null || holder.EmployeeId != actor.EmployeeId)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, "Only the holder of the Leave Master Approver position can override.");
        }

        if (actor.EmployeeId == Instance.RequesterEmployeeId)
        {
            return ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, $"The Leave Master Approver cannot {verb} their own transaction.");
        }

        masterPosition = position;
        acting = holder.IsActing;
        return null;
    }

    // ---- recording -----------------------------------------------------------------------------------------------

    private void Unresolved(ApprovalStep step, RoutingExceptionCode code, string message)
    {
        step.MarkUnresolved(code, message, now);
        Record(step, ApprovalEventType.RoutingException, null, detail: $"{code}: {message}");
    }

    /// <summary>A retry that still cannot route: logged only when the reason changed.</summary>
    private void StillUnresolved(ApprovalStep step, RoutingExceptionCode code, string message)
    {
        var truncated = ApprovalStep.Truncate(message, ApprovalStep.ExceptionMessageMaxLength);
        if (step.Status == ApprovalStepStatus.Unresolved && step.ExceptionCode == code && step.ExceptionMessage == truncated)
        {
            step.NoteRoutingAttempt(now);
            return;
        }

        step.MarkUnresolved(code, message, now);
        Record(step, ApprovalEventType.RetryStillUnresolved, null, detail: $"{code}: {message}");
    }

    private void WithdrawOpenSteps()
    {
        foreach (var step in Instance.Steps.Where(s => s.IsOpen))
        {
            step.Withdraw(now);
        }
    }

    private ApprovalEvent Record(
        ApprovalStep? step,
        ApprovalEventType type,
        EventActor? actor,
        IEnumerable<int>? positionIds = null,
        string? detail = null,
        string? comment = null)
    {
        var approvalEvent = ApprovalEvent.Create(changeSetId, Instance, step, type, now, actor, positionIds, detail, comment);
        Instance.Record(approvalEvent);
        return approvalEvent;
    }

    private static EventActor Actor(ApprovalActor actor, int positionId, bool acting, bool master) =>
        new(actor.UserId, actor.EmployeeId, positionId, acting, master);
}
