using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.ApprovalRouting;

/// <summary>
/// Approval routing engine (approval workflow phase 3, docs/approval-engine-design.md). One engine for all five
/// transaction types; rights belong to positions. Every action is ONE database transaction:
/// <list type="number">
/// <item>load the run and today's routing data, and check the version the user saw;</item>
/// <item>apply the action (<see cref="ApprovalRun"/>);</item>
/// <item>save the run only while it still has the version read (a concurrent action gets a conflict, nothing is written);</item>
/// <item>change the transaction row with its own conditional update and history when the run started or finished;</item>
/// <item>on final approval, post the balance movement through its <see cref="IApprovalPostingHandler"/>.</item>
/// </list>
/// Safety: runs can only start while <see cref="ApprovalProcessingOptions.SubmissionEnabled"/> is on, and a final
/// approval is refused while no posting handler exists for its type, so nothing can become Approved without its single
/// ledger posting. Every action that can change a balance takes the employee's balance lock (after the
/// approval-configuration lock, when it takes that one) before it changes the run.
/// </summary>
public sealed class ApprovalEngine(
    IApprovalRepository repository,
    ApprovalRoutingDataLoader loader,
    IApprovalSubjects subjects,
    IEnumerable<IApprovalPostingHandler> postingHandlers,
    IUserEmployeeLink userEmployees,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    ApprovalProcessingOptions options,
    IEmployeeBalanceLock balanceLock)
{
    public const int ReasonMaxLength = 500;

    /// <summary>V3: Reason for Cancellation, max 100 characters.</summary>
    public const int CancellationReasonMaxLength = 100;

    public const string ProcessingOffMessage =
        "Approval processing is switched off (ApprovalProcessing:SubmissionEnabled). Nothing was changed.";

    public const string SubmissionOffMessage =
        "Submitting for approval is switched off (ApprovalProcessing:SubmissionEnabled). The draft was not changed.";

    /// <summary>Submission and approval actions are switched on (ApprovalProcessing:SubmissionEnabled).</summary>
    public bool ProcessingEnabled => options.SubmissionEnabled;

    private const string ChangedMessage = "This transaction was actioned by someone else in the meantime. Refresh it and try again.";

    // ---- submission -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs a submission or a pending edit of <paramref name="employeeId"/>'s transaction as ONE database transaction:
    /// the approval-configuration lock (shared), then the employee's balance lock, then <paramref name="work"/>, which
    /// revalidates, reserves and calls <see cref="SubmitAsync"/> or <see cref="ResubmitAsync"/> (they join it). Nothing is
    /// kept unless <paramref name="work"/> succeeds.
    /// </summary>
    public Task<OperationResult<T>> RunSubmissionAsync<T>(int employeeId, Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class => RunSubmissionAsync([employeeId], work, cancellationToken);

    /// <summary>
    /// As <see cref="RunSubmissionAsync{T}(int, Func{Task{OperationResult{T}}}, CancellationToken)"/> for several
    /// employees at once (a bulk upload batch): their balance locks are taken in ascending order, so two batches never
    /// wait for each other in a cycle.
    /// </summary>
    public async Task<OperationResult<T>> RunSubmissionAsync<T>(IReadOnlyCollection<int> employeeIds, Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(employeeIds);
        ArgumentNullException.ThrowIfNull(work);
        if (!options.SubmissionEnabled)
        {
            return OperationResult.Conflict<T>(SubmissionOffMessage);
        }

        try
        {
            return await repository.ExecuteInTransactionAsync(async () =>
            {
                await LockBalancesAsync(employeeIds, cancellationToken);
                return await work();
            }, configurationLock: true, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<T>(ChangedMessage);
        }
    }

    /// <summary>Submits a draft transaction: Draft → Submitted, and starts round 1 of its approval run.</summary>
    public async Task<OperationResult<ApprovalInstance>> SubmitAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!options.SubmissionEnabled)
        {
            return OperationResult.Conflict<ApprovalInstance>(SubmissionOffMessage);
        }

        return await repository.ExecuteInTransactionAsync(async () =>
        {
            var info = await subjects.GetAsync(subject, cancellationToken);
            if (info is null)
            {
                return OperationResult.NotFound<ApprovalInstance>("The transaction does not exist.");
            }

            if (info.Status != LeaveRequestStatus.Draft || subject.IsBatch)
            {
                return OperationResult.Conflict<ApprovalInstance>("Only a draft can be submitted.");
            }

            await LockBalancesAsync(info.BalanceEmployees, cancellationToken);
            var now = UtcNowToTheSecond();
            if (!await subjects.TryApplyAsync(subject, SubjectTransition.Submit, currentUser.UserId, null, null, "Submitted for approval.", now, cancellationToken))
            {
                return OperationResult.Conflict<ApprovalInstance>(ChangedMessage);
            }

            return await StartRoundAsync(info, 1, LeaveRequestStatus.Draft, now, cancellationToken);
        }, configurationLock: true, cancellationToken);
    }

    /// <summary>
    /// Supersedes the pending run of a transaction that was edited (before its first approval) and starts the next
    /// round with today's configuration and hierarchy. The caller has saved the edited transaction (still Submitted)
    /// and calls this inside the same database transaction; it fails with a conflict once a level was approved.
    /// </summary>
    public async Task<OperationResult<ApprovalInstance>> ResubmitAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!options.SubmissionEnabled)
        {
            return OperationResult.Conflict<ApprovalInstance>(SubmissionOffMessage);
        }

        return await repository.ExecuteInTransactionAsync(async () =>
        {
            var info = await subjects.GetAsync(subject, cancellationToken);
            var current = await repository.GetCurrentAsync(subject, cancellationToken);
            if (info is null || current is null)
            {
                return OperationResult.NotFound<ApprovalInstance>("The transaction has no approval run.");
            }

            if (subject.IsBatch)
            {
                return OperationResult.Conflict<ApprovalInstance>("A bulk upload batch cannot be edited. Cancel it, correct the file and upload it again.");
            }

            await LockBalancesAsync(info.BalanceEmployees, cancellationToken);
            var now = UtcNowToTheSecond();
            var data = await loader.LoadAsync(info.BalanceEmployees, cancellationToken);
            var actor = await ActorAsync(cancellationToken);
            var superseded = ApprovalRun.For(current, data, now).Supersede(actor);
            if (!superseded.Succeeded)
            {
                return Refused<ApprovalInstance>(superseded);
            }

            // First the old round leaves the "one current run" indexes, then the next round is inserted.
            await repository.SaveAsync(current, cancellationToken);
            return await StartRoundAsync(info, (short)(current.RoundNo + 1), LeaveRequestStatus.Submitted, now, cancellationToken);
        }, configurationLock: true, cancellationToken);
    }

    /// <summary>
    /// Starts the approval run of a bulk upload batch that was just created, with its transactions submitted, inside the
    /// caller's database transaction (which holds the configuration lock and every employee's balance lock). The
    /// uploader is the requester: they can never approve their own batch. Refused (and the caller rolls back) when no
    /// active default Bulk Upload workflow exists.
    /// </summary>
    public async Task<OperationResult<ApprovalInstance>> SubmitBatchAsync(int uploadBatchId, CancellationToken cancellationToken)
    {
        if (!options.SubmissionEnabled)
        {
            return OperationResult.Conflict<ApprovalInstance>(SubmissionOffMessage);
        }

        var subject = new ApprovalSubjectRef(ApprovalTransactionType.BulkUpload, uploadBatchId);
        return await repository.ExecuteInTransactionAsync(async () =>
        {
            var info = await subjects.GetAsync(subject, cancellationToken);
            if (info is null || info.Status != LeaveRequestStatus.Submitted)
            {
                return OperationResult.NotFound<ApprovalInstance>("The bulk upload batch does not exist.");
            }

            return await StartRoundAsync(info, 1, LeaveRequestStatus.Draft, UtcNowToTheSecond(), cancellationToken);
        }, configurationLock: true, cancellationToken);
    }

    private async Task<OperationResult<ApprovalInstance>> StartRoundAsync(
        ApprovalSubjectInfo info,
        short roundNo,
        LeaveRequestStatus previousStatus,
        DateTime now,
        CancellationToken cancellationToken)
    {
        // A batch's requester is its uploader (the self-approval rule); a transaction's is its employee.
        var requester = info.Ref.IsBatch ? await userEmployees.GetEmployeeIdAsync(currentUser.UserId, cancellationToken) : info.EmployeeId;
        var data = await loader.LoadAsync(info.EmployeeId is int employee ? [employee] : [], cancellationToken);
        var (run, error) = ApprovalRun.Submit(info.Ref, roundNo, requester, data.SetupOf(info.Ref.TransactionType), data,
            currentUser.UserId, previousStatus, now);
        if (run is null)
        {
            return OperationResult.Invalid<ApprovalInstance>(string.Empty, error!);
        }

        repository.Add(run.Instance);
        await repository.SaveAsync(run.Instance, cancellationToken);
        var finished = await ApplyOutcomeAsync(run.Instance, null, now, cancellationToken);
        return finished ?? OperationResult.Succeeded(run.Instance);
    }

    // ---- approver actions -----------------------------------------------------------------------------------------

    public Task<OperationResult<ApprovalInstance>> ApproveAsync(int instanceId, int version, string? comment, CancellationToken cancellationToken) =>
        ActAsync(instanceId, version, comment, maxLength: ApprovalStep.CommentMaxLength, (run, _, actor, text) => run.Approve(actor, text), cancellationToken);

    public Task<OperationResult<ApprovalInstance>> DeclineAsync(int instanceId, int version, string? reason, CancellationToken cancellationToken) =>
        ActAsync(instanceId, version, reason, ReasonMaxLength, (run, _, actor, text) => run.Decline(actor, text), cancellationToken);

    public Task<OperationResult<ApprovalInstance>> OverrideApproveAsync(int instanceId, int version, string? reason, CancellationToken cancellationToken) =>
        ActAsync(instanceId, version, reason, ReasonMaxLength, (run, _, actor, text) => run.OverrideApprove(actor, text), cancellationToken);

    public Task<OperationResult<ApprovalInstance>> OverrideDeclineAsync(int instanceId, int version, string? reason, CancellationToken cancellationToken) =>
        ActAsync(instanceId, version, reason, ReasonMaxLength, (run, _, actor, text) => run.OverrideDecline(actor, text), cancellationToken);

    /// <summary>
    /// Cancels a pending transaction (agreed 2026-11-02): only the person who captured it (or uploaded the batch), and
    /// only until a level has been approved. Permissions, including the EMS superuser flag, never give the right to
    /// cancel someone else's transaction; once a level is approved, only the approval chain's positions and the Master
    /// Approver act on it (approve or decline). A reason is required.
    /// </summary>
    public async Task<OperationResult<ApprovalInstance>> CancelAsync(int instanceId, int version, string? reason, CancellationToken cancellationToken)
    {
        var actor = await ActorAsync(cancellationToken);
        return await ActAsync(instanceId, version, reason, ReasonMaxLength, (run, info, _, text) =>
        {
            if (info.CapturedBy != actor.UserId)
            {
                return ApprovalActionResult.Refused(ApprovalRefusal.NotAllowed, info.Ref.IsBatch
                    ? "Only the person who uploaded this batch can cancel it. The approvers can decline it."
                    : "Only the person who captured this transaction can cancel it. The approvers can decline it.");
            }

            return run.Instance.HasHumanApproval
                ? ApprovalActionResult.Refused(ApprovalRefusal.Conflict,
                    "This has already been approved at a level, so it can no longer be cancelled. The approvers can still decline it.")
                : run.Cancel(actor, text);
        }, cancellationToken);
    }

    /// <summary>
    /// Cancels the pending run of a submitted transaction (the cancel buttons of the capture and adjustment pages). The
    /// caller has checked the transaction's own version; the run is cancelled at its current version.
    /// </summary>
    public async Task<OperationResult<ApprovalInstance>> CancelPendingAsync(ApprovalSubjectRef subject, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var pending = (await repository.GetRoundsAsync(subject, cancellationToken)).FirstOrDefault(r => r.IsPending);
        return pending is null
            ? OperationResult.Conflict<ApprovalInstance>("This transaction is no longer awaiting approval. Reload it to see its current status.")
            : await CancelAsync(pending.Id, pending.Version, reason, cancellationToken);
    }

    /// <summary>The user may cancel this pending transaction: they captured it and no level has been approved yet.</summary>
    public static bool MayCancelPending(ApprovalInstance? run, int capturedBy, int userId) =>
        run is { IsPending: true, HasHumanApproval: false } && capturedBy == userId;

    /// <summary>
    /// Cancels APPROVED leave (agreed 2026-10-29): only a holder of a position of the approved run's final level, or the
    /// Leave Master Approver, never the employee; only while every leave date is still in the future (taken leave is
    /// corrected with an adjustment); a reason is required. One transaction: Approved → Cancelled with history (who, as
    /// which position), the days are freed, and the ledger entries are reversed with new negated rows. Approved
    /// adjustments, encashments and opening balances are never cancelled.
    /// </summary>
    public async Task<OperationResult<ApprovalInstance>> CancelApprovedAsync(ApprovalSubjectRef subject, string? reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!options.SubmissionEnabled)
        {
            return OperationResult.Conflict<ApprovalInstance>(ProcessingOffMessage);
        }

        if (!subject.IsRequest)
        {
            return OperationResult.Conflict<ApprovalInstance>(
                "Approved adjustments, encashments and opening balances cannot be cancelled. Capture a new adjustment to correct the balance.");
        }

        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return OperationResult.Invalid<ApprovalInstance>("reason", "Please Complete the Reason for Cancelation.");
        }

        if (trimmed.Length > CancellationReasonMaxLength)
        {
            return OperationResult.Invalid<ApprovalInstance>("reason", $"The reason for cancellation cannot be longer than {CancellationReasonMaxLength} characters.");
        }

        var actor = await ActorAsync(cancellationToken);
        var handler = postingHandlers.FirstOrDefault(h => h.PostsFor(subject.TransactionType));
        if (handler is null)
        {
            return OperationResult.Conflict<ApprovalInstance>(ProcessingOffMessage);
        }

        return await repository.ExecuteInTransactionAsync(async () =>
        {
            var info = await subjects.GetAsync(subject, cancellationToken);
            var run = info is null ? null : await ApprovedRunOfAsync(info, cancellationToken);
            if (info is null || run is null)
            {
                return OperationResult.NotFound<ApprovalInstance>("The leave request does not exist.");
            }

            if (info.Status != LeaveRequestStatus.Approved || run.Status != ApprovalInstanceStatus.Approved)
            {
                return OperationResult.Conflict<ApprovalInstance>("Only approved leave can be cancelled here.");
            }

            var data = await loader.LoadAsync(info.BalanceEmployees, cancellationToken);
            var own = actor.EmployeeId is int me && me == info.EmployeeId;
            if (own || actor.EmployeeId is not int employeeId || ApprovalRun.CancellationAuthority(run, employeeId, data) is not { } authority)
            {
                return OperationResult.Forbidden<ApprovalInstance>(own
                    ? "You cannot cancel your own approved leave. Ask your final approver or the Leave Master Approver."
                    : "Only the final approver or the Leave Master Approver can cancel approved leave.");
            }

            if (info.FirstDate <= data.Today)
            {
                return OperationResult.Conflict<ApprovalInstance>(
                    "Only approved leave that has not started yet can be cancelled. Leave already taken is corrected with a leave adjustment.");
            }

            await LockBalancesAsync(info.BalanceEmployees, cancellationToken);
            var now = UtcNowToTheSecond();
            var by = authority.IsMasterApprover ? "the Leave Master Approver" : "the final approver";
            var comment = $"Approved leave cancelled by {by} ({Workspace.WorkspaceService.PositionLabel(data.DescriptionOf(authority.PositionId), authority.PositionId)}{(authority.IsActing ? ", acting" : string.Empty)}).";
            if (!await subjects.TryApplyAsync(subject, SubjectTransition.CancelApproved, currentUser.UserId, null, trimmed, comment, now, cancellationToken))
            {
                return OperationResult.Conflict<ApprovalInstance>(ChangedMessage);
            }

            await handler.ReverseAsync(subject, currentUser.UserId, cancellationToken);
            return OperationResult.Succeeded(run);
        }, configurationLock: false, cancellationToken);
    }

    /// <summary>
    /// Whether the signed-in user may cancel this approved leave now (the same rules as <see cref="CancelApprovedAsync"/>).
    /// <paramref name="run"/> is the request's approved run, or its batch's; <paramref name="leaveEmployeeId"/> the
    /// employee whose leave it is (never allowed).
    /// </summary>
    public static bool MayCancelApproved(ApprovalInstance? run, int? employeeId, DateOnly firstDate, IApprovalRoutingData data, int? leaveEmployeeId = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        return run is { Status: ApprovalInstanceStatus.Approved } && (run.Subject.IsRequest || run.Subject.IsBatch) && employeeId is int me
            && me != (leaveEmployeeId ?? run.EmployeeId)
            && firstDate > data.Today && ApprovalRun.CancellationAuthority(run, me, data) is not null;
    }

    /// <summary>Whether the signed-in user may cancel this approved leave now.</summary>
    public async Task<bool> MayCancelApprovedAsync(ApprovalSubjectRef subject, DateOnly firstDate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!options.SubmissionEnabled || !subject.IsRequest)
        {
            return false;
        }

        var info = await subjects.GetAsync(subject, cancellationToken);
        var run = info is null ? null : await ApprovedRunOfAsync(info, cancellationToken);
        if (run is null)
        {
            return false;
        }

        var actor = await ActorAsync(cancellationToken);
        return MayCancelApproved(run, actor.EmployeeId, firstDate, await loader.LoadAsync(info!.BalanceEmployees, cancellationToken), info.EmployeeId);
    }

    /// <summary>
    /// The approval run that approved a leave request: its own, or the run of the bulk upload batch it was approved in
    /// (whose final level and the Master Approver may then cancel it).
    /// </summary>
    public async Task<ApprovalInstance?> ApprovedRunOfAsync(ApprovalSubjectInfo info, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(info);
        var subject = info.UploadBatchId is int batchId ? new ApprovalSubjectRef(ApprovalTransactionType.BulkUpload, batchId) : info.Ref;
        return (await repository.GetRoundsAsync(subject, cancellationToken)).FirstOrDefault(r => r.Status == ApprovalInstanceStatus.Approved);
    }

    /// <summary>
    /// A submitted transaction can still be edited (and resubmitted) by its capturer: it is pending and no level has been
    /// approved by a person in its current round. Its documents can be changed while this holds.
    /// </summary>
    public async Task<bool> IsEditableWhilePendingAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken) =>
        (await repository.GetRoundsAsync(subject, cancellationToken)).FirstOrDefault(r => r.IsPending) is { HasHumanApproval: false };

    private async Task<OperationResult<ApprovalInstance>> ActAsync(
        int instanceId,
        int version,
        string? text,
        int maxLength,
        Func<ApprovalRun, ApprovalSubjectInfo, ApprovalActor, string?, ApprovalActionResult> action,
        CancellationToken cancellationToken)
    {
        // Approval actions are part of transaction processing: off until the ledger integration (agreed 2026-10-28).
        if (!options.SubmissionEnabled)
        {
            return OperationResult.Conflict<ApprovalInstance>(ProcessingOffMessage);
        }

        var trimmed = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        if (trimmed is { Length: var length } && length > maxLength)
        {
            return OperationResult.Invalid<ApprovalInstance>("reason", $"The reason cannot be longer than {maxLength} characters.");
        }

        var actor = await ActorAsync(cancellationToken);
        try
        {
            return await repository.ExecuteInTransactionAsync(async () =>
            {
                var instance = await repository.GetAsync(instanceId, cancellationToken);
                if (instance is null)
                {
                    return OperationResult.NotFound<ApprovalInstance>("The approval does not exist.");
                }

                if (instance.Version != version)
                {
                    return OperationResult.Conflict<ApprovalInstance>(ChangedMessage);
                }

                var info = await subjects.GetAsync(instance.Subject, cancellationToken);
                if (info is null)
                {
                    return OperationResult.NotFound<ApprovalInstance>("The transaction does not exist.");
                }

                // Before the run changes: a final approval posts to the employee's balance (every employee of a batch).
                await LockBalancesAsync(info.BalanceEmployees, cancellationToken);
                var now = UtcNowToTheSecond();
                var data = await loader.LoadAsync(info.EmployeeId is int employee ? [employee] : [], cancellationToken);
                var result = action(ApprovalRun.For(instance, data, now), info, actor, trimmed);
                if (!result.Succeeded)
                {
                    return Refused<ApprovalInstance>(result);
                }

                await repository.SaveAsync(instance, cancellationToken);
                return await ApplyOutcomeAsync(instance, trimmed, now, cancellationToken) ?? OperationResult.Succeeded(instance);
            }, configurationLock: false, cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<ApprovalInstance>(ChangedMessage);
        }
    }

    // ---- retries ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Retries every pending run with an Unresolved step, one run per transaction, with today's configuration. A run
    /// actioned meanwhile is skipped (it is retried next time). Returns how many runs changed.
    /// </summary>
    public async Task<int> RetryUnresolvedAsync(CancellationToken cancellationToken)
    {
        var changed = 0;
        foreach (var instanceId in await repository.GetPendingWithUnresolvedAsync(cancellationToken))
        {
            try
            {
                var result = await repository.ExecuteInTransactionAsync(async () =>
                {
                    var instance = await repository.GetAsync(instanceId, cancellationToken);
                    if (instance is null || !instance.IsPending || await subjects.GetAsync(instance.Subject, cancellationToken) is not { } info)
                    {
                        return OperationResult.Succeeded(new RetryOutcome(false));
                    }

                    await LockBalancesAsync(info.BalanceEmployees, cancellationToken);
                    var now = UtcNowToTheSecond();
                    var data = await loader.LoadAsync(info.EmployeeId is int employee ? [employee] : [], cancellationToken);
                    var retried = ApprovalRun.For(instance, data, now).Retry();
                    await repository.SaveAsync(instance, cancellationToken);
                    var finished = await ApplyOutcomeAsync(instance, null, now, cancellationToken);
                    return finished is { Status: not OperationStatus.Succeeded }
                        ? OperationResult.Conflict<RetryOutcome>(finished.Message ?? ChangedMessage)
                        : OperationResult.Succeeded(new RetryOutcome(retried.Changed));
                }, configurationLock: true, cancellationToken);
                if (result is { Status: OperationStatus.Succeeded, Value.Changed: true })
                {
                    changed++;
                }
            }
            catch (ConcurrencyConflictException)
            {
                // Actioned by someone else meanwhile: nothing was written; the next retry sees the new state.
            }
        }

        return changed;
    }

    private sealed record RetryOutcome(bool Changed);

    // ---- queries ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The signed-in user's pending approvals: runs whose current level has a position they hold today (never their
    /// own); and, for the holder of the Leave Master Approver position, every other pending run (override only).
    /// </summary>
    public async Task<IReadOnlyList<ApprovalQueueItem>> GetQueueAsync(CancellationToken cancellationToken)
    {
        var actor = await ActorAsync(cancellationToken);
        if (actor.EmployeeId is not int employeeId)
        {
            return [];
        }

        var pending = await repository.GetPendingAsync(cancellationToken);
        var data = await loader.LoadAsync([], cancellationToken);
        var isMaster = data.MasterApproverPositionId is int master && data.HolderOf(master, data.Today).EmployeeId == employeeId;
        var items = new List<ApprovalQueueItem>();
        foreach (var instance in pending.Where(i => i.RequesterEmployeeId != employeeId))
        {
            var step = instance.CurrentStep;
            var held = step is { Status: ApprovalStepStatus.Pending } ? ApprovalRun.AuthorityOver(instance, step, employeeId, data) : null;
            if (held is null && !isMaster)
            {
                continue;
            }

            items.Add(new ApprovalQueueItem(instance.Id, instance.Version, instance.Subject, instance.EmployeeId, step?.LevelNo ?? 0,
                instance.LevelCount, step?.Status ?? ApprovalStepStatus.Unresolved, held?.PositionId, held?.IsActing ?? false, isMaster,
                instance.SubmittedDate));
        }

        return [.. items.OrderBy(i => i.SubmittedDate).ThenBy(i => i.InstanceId)];
    }

    /// <summary>
    /// Pending runs that need attention: an unresolved current level (routing exception); a pending level none of
    /// whose positions has an independent holder today (vacated after it became current); and open levels that keep a
    /// position disabled or made obsolete after routing (flagged only: assigned positions are never rerouted).
    /// </summary>
    public async Task<IReadOnlyList<ApprovalExceptionItem>> GetExceptionsAsync(CancellationToken cancellationToken)
    {
        var pending = await repository.GetPendingAsync(cancellationToken);
        var data = await loader.LoadAsync([], cancellationToken);
        var items = new List<ApprovalExceptionItem>();
        foreach (var instance in pending)
        {
            var step = instance.CurrentStep;
            if (step is null)
            {
                continue;
            }

            if (step.Status == ApprovalStepStatus.Unresolved)
            {
                items.Add(new(instance.Id, instance.Version, instance.Subject, instance.EmployeeId, step.LevelNo, ApprovalExceptionKind.RoutingException,
                    step.ExceptionCode, [.. step.Positions.Select(p => p.PositionId)], step.ExceptionMessage ?? "Routing exception.", instance.SubmittedDate));
            }
            else if (step.Status == ApprovalStepStatus.Pending
                     && step.Positions.All(p => data.HolderOf(p.PositionId, data.Today).EmployeeId is not int holder || holder == instance.RequesterEmployeeId))
            {
                items.Add(new(instance.Id, instance.Version, instance.Subject, instance.EmployeeId, step.LevelNo, ApprovalExceptionKind.NoIndependentHolder,
                    null, [.. step.Positions.Select(p => p.PositionId)],
                    "No independent holder of the level's positions today: the request stays with the positions; the Leave Master Approver can intervene.",
                    instance.SubmittedDate));
            }

            foreach (var open in instance.Steps.Where(s => s.IsOpen).OrderBy(s => s.LevelNo))
            {
                var disabled = open.Positions.Where(p => !data.IsPositionActive(p.PositionId)).Select(p => p.PositionId).ToList();
                if (disabled.Count > 0)
                {
                    items.Add(new(instance.Id, instance.Version, instance.Subject, instance.EmployeeId, open.LevelNo, ApprovalExceptionKind.DisabledPosition,
                        null, disabled,
                        $"Level {open.LevelNo} keeps {string.Join("; ", disabled.Select(id => $"{data.DescriptionOf(id)} ({id})"))}, now disabled or obsolete. " +
                        "Assigned positions are not rerouted; correct the configuration or the Leave Master Approver can intervene.",
                        instance.SubmittedDate));
                }
            }
        }

        return [.. items.OrderBy(i => i.SubmittedDate).ThenBy(i => i.InstanceId).ThenBy(i => i.LevelNo)];
    }

    public async Task<ApprovalHistory> GetHistoryAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken) =>
        new(await repository.GetRoundsAsync(subject, cancellationToken), await repository.GetEventsAsync(subject, cancellationToken));

    /// <summary>The signed-in user holds the Leave Master Approver position today.</summary>
    public async Task<bool> IsMasterApproverAsync(CancellationToken cancellationToken)
    {
        var actor = await ActorAsync(cancellationToken);
        if (actor.EmployeeId is not int employeeId)
        {
            return false;
        }

        var data = await loader.LoadAsync([], cancellationToken);
        return data.MasterApproverPositionId is int master && data.HolderOf(master, data.Today).EmployeeId == employeeId;
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// When the run finished in this action, changes the transaction row (and, on approval, posts its balance
    /// movement). Returns a failure (the caller's transaction then rolls back) or null when all is done.
    /// </summary>
    private async Task<OperationResult<ApprovalInstance>?> ApplyOutcomeAsync(ApprovalInstance instance, string? reason, DateTime now, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var subject = instance.Subject;
        switch (instance.Status)
        {
            case ApprovalInstanceStatus.Approved:
                var handler = postingHandlers.FirstOrDefault(h => h.PostsFor(instance.TransactionType));
                if (handler is null)
                {
                    return OperationResult.Conflict<ApprovalInstance>(
                        $"Final approval of {ApprovalTransactionTypes.Label(instance.TransactionType)} is not available yet: its ledger posting is not integrated. Nothing was changed.");
                }

                var comment = instance.Outcome switch
                {
                    ApprovalOutcome.ApprovedAutomatically => "Approved automatically: the requester was the only eligible approver at every level; no independent approval took place.",
                    ApprovalOutcome.ApprovedByMasterApprover => "Approved by the Leave Master Approver (override).",
                    _ => "Approved: final approval level completed.",
                };
                if (!await subjects.TryApplyAsync(subject, SubjectTransition.Approve, userId, instance.CompletedBy, null, comment, now, cancellationToken))
                {
                    return OperationResult.Conflict<ApprovalInstance>(ChangedMessage);
                }

                return await handler.PostAsync(subject, userId, cancellationToken) is { } refusal
                    ? OperationResult.Conflict<ApprovalInstance>(refusal)
                    : null;

            case ApprovalInstanceStatus.Declined:
                return await subjects.TryApplyAsync(subject, SubjectTransition.Decline, userId, userId, reason,
                        instance.Outcome == ApprovalOutcome.DeclinedByMasterApprover ? "Declined by the Leave Master Approver." : "Declined.", now, cancellationToken)
                    ? null
                    : OperationResult.Conflict<ApprovalInstance>(ChangedMessage);

            case ApprovalInstanceStatus.Cancelled:
                return await subjects.TryApplyAsync(subject, SubjectTransition.Cancel, userId, null, reason, "Cancelled while pending approval.", now, cancellationToken)
                    ? null
                    : OperationResult.Conflict<ApprovalInstance>(ChangedMessage);

            default:
                return null;
        }
    }

    /// <summary>The balance locks of every employee concerned, in ascending order (the caller's transaction owns them).</summary>
    private async Task LockBalancesAsync(IEnumerable<int> employeeIds, CancellationToken cancellationToken)
    {
        foreach (var employeeId in employeeIds.Distinct().Order())
        {
            await balanceLock.AcquireAsync(employeeId, cancellationToken);
        }
    }

    private async Task<ApprovalActor> ActorAsync(CancellationToken cancellationToken) =>
        new(currentUser.UserId, await userEmployees.GetEmployeeIdAsync(currentUser.UserId, cancellationToken));

    private static OperationResult<T> Refused<T>(ApprovalActionResult result)
        where T : class => result.Refusal switch
        {
            ApprovalRefusal.NotAllowed => OperationResult.Forbidden<T>(result.Message!),
            ApprovalRefusal.Invalid => OperationResult.Invalid<T>("reason", result.Message!),
            _ => OperationResult.Conflict<T>(result.Message!),
        };

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
