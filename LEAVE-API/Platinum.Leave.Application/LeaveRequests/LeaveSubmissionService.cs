using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.ApprovalRouting;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.LeaveRequests;

/// <summary>What the user may do with a saved transaction now (the API enforces the same rules).</summary>
/// <param name="CanEdit">A draft, or a submitted transaction before its first approval by a person.</param>
/// <param name="CanCancel">A draft or a pending transaction (the engine checks who may cancel a pending one).</param>
/// <param name="CanCancelApproved">Approved leave not yet started, for its final approver or the Leave Master Approver.</param>
/// <param name="Notice">Why actions are not available: submission is switched off, or the transaction is decided with its bulk upload batch.</param>
public sealed record TransactionActions(bool CanSubmit, bool CanEdit, bool CanCancel, bool CanCancelApproved, bool ProcessingEnabled, string? Notice);

/// <summary>
/// Submission and the life of a submitted transaction, for all five transaction types
/// (docs/leave-transaction-integration-design.md B1-B7). Every change is ONE database transaction, taken through
/// <see cref="ApprovalEngine.RunSubmissionAsync{T}(int, Func{Task{OperationResult{T}}}, CancellationToken)"/> (approval-configuration lock, then the employee's balance lock):
/// <list type="bullet">
/// <item>Submit: re-read the draft as the user saw it, revalidate it (every error and warning blocks), reserve the units
/// (a request's day allocations; a negative adjustment or encashment reserves through its own status), then start the
/// approval run. A run approved automatically posts in the same transaction.</item>
/// <item>Edit while pending: only before the first approval by a person; the new values are revalidated without the
/// transaction's own reservation, saved with new allocations, and a new approval round replaces the old one.</item>
/// <item>Cancel: only by the person who captured it (a draft, or a pending transaction until a level is approved);
/// approved leave by its final approver or the Leave Master Approver only.</item>
/// </list>
/// </summary>
public sealed class LeaveSubmissionService(
    LeaveCaptureService capture,
    LeaveAdjustmentService adjustmentService,
    ILeaveRequestRepository requests,
    ILeaveAdjustmentRepository adjustments,
    ApprovalEngine engine,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    private const string RequestChanged =
        "This leave request was changed by another user after you opened it. Reload it to see their changes, then try again.";

    private const string AdjustmentChanged =
        "This adjustment was changed by another user after you opened it. Reload it to see their changes, then try again.";

    private const string DaysChanged =
        "The leave days of this draft have changed since it was saved (work schedule or public holidays). Open it, check the days and save it again before submitting.";

    public bool ProcessingEnabled => engine.ProcessingEnabled;

    // ---- leave requests ---------------------------------------------------------------------------------------------

    public async Task<OperationResult<LeaveRequest>> SubmitRequestAsync(int id, long version, int? restrictToEmployeeId, CancellationToken cancellationToken)
    {
        var current = await capture.GetAsync(id, restrictToEmployeeId, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveRequest>("The leave request does not exist.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveRequest>(RequestChanged);
        }

        if (!current.IsDraft)
        {
            return OperationResult.Conflict<LeaveRequest>("Only a draft leave request can be submitted.");
        }

        return await RunAsync(current.EmployeeId, async () =>
        {
            var fresh = await requests.GetAsync(id, cancellationToken);
            if (fresh is null || fresh.Version != version || !fresh.IsDraft)
            {
                return OperationResult.Conflict<LeaveRequest>(RequestChanged);
            }

            var check = (await capture.CheckAsync(fresh.EmployeeId, fresh.Details, id, cancellationToken))!;
            if (Refused<LeaveRequest>(check) is { } refused)
            {
                return refused;
            }

            if (!SameDays(fresh, check.Evaluation.Calculation!))
            {
                return OperationResult.Invalid<LeaveRequest>(string.Empty, DaysChanged);
            }

            await requests.ReplaceAllocationsAsync(id, check.Evaluation.Allocation!.Allocations, cancellationToken);
            var submitted = await engine.SubmitAsync(SubjectOf(fresh), cancellationToken);
            return submitted.Status == OperationStatus.Succeeded
                ? OperationResult.Succeeded((await requests.GetAsync(id, cancellationToken))!)
                : Failed<LeaveRequest>(submitted);
        }, cancellationToken);
    }

    /// <summary>Saves changes: a draft as before; a submitted request before its first approval, resubmitting it.</summary>
    public async Task<OperationResult<LeaveRequest>> UpdateRequestAsync(
        int id,
        long version,
        LeaveRequestDetails details,
        int? restrictToEmployeeId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var current = await capture.GetAsync(id, restrictToEmployeeId, cancellationToken);
        if (current is null || current.Status != LeaveRequestStatus.Submitted)
        {
            return await capture.UpdateDraftAsync(id, version, details, restrictToEmployeeId, cancellationToken);
        }

        if (current.UploadBatchId is int batchId)
        {
            return OperationResult.Conflict<LeaveRequest>(InBatch(batchId));
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveRequest>(RequestChanged);
        }

        return await RunAsync(current.EmployeeId, async () =>
        {
            var fresh = await requests.GetAsync(id, cancellationToken);
            if (fresh is null || fresh.Version != version || fresh.Status != LeaveRequestStatus.Submitted)
            {
                return OperationResult.Conflict<LeaveRequest>(RequestChanged);
            }

            var check = (await capture.CheckAsync(fresh.EmployeeId, details, id, cancellationToken))!;
            if (Refused<LeaveRequest>(check) is { } refused)
            {
                return refused;
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var updated = fresh.WithPendingChanges(details, check.Reason, check.Evaluation.Calculation!, userId, now);
            if (!await requests.TryUpdateAsync(updated, fresh, cancellationToken))
            {
                return OperationResult.Conflict<LeaveRequest>(RequestChanged);
            }

            await requests.ReplaceAllocationsAsync(id, check.Evaluation.Allocation!.Allocations, cancellationToken);
            await requests.AddHistoryAsync(LeaveRequestHistory.Capture(updated, LeaveRequestChangeType.Updated, "Edited while awaiting approval and resubmitted.", userId, now), cancellationToken);
            var resubmitted = await engine.ResubmitAsync(SubjectOf(fresh), cancellationToken);
            return resubmitted.Status == OperationStatus.Succeeded
                ? OperationResult.Succeeded((await requests.GetAsync(id, cancellationToken))!)
                : Failed<LeaveRequest>(resubmitted);
        }, cancellationToken);
    }

    /// <summary>
    /// Cancels a request: a draft or a pending one only by the person who captured it (pending: until a level is
    /// approved); approved leave only by its final approver or the Leave Master Approver.
    /// </summary>
    public async Task<OperationResult<LeaveRequest>> CancelRequestAsync(
        int id,
        long version,
        string? reason,
        int? restrictToEmployeeId,
        CancellationToken cancellationToken)
    {
        var current = await capture.GetAsync(id, restrictToEmployeeId, cancellationToken);
        if (current is null || current.IsDraft)
        {
            return await capture.CancelDraftAsync(id, version, reason, restrictToEmployeeId, cancellationToken);
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveRequest>(RequestChanged);
        }

        if (current is { Status: LeaveRequestStatus.Submitted, UploadBatchId: int batchId })
        {
            return OperationResult.Conflict<LeaveRequest>(InBatch(batchId));
        }

        if (CheckReason(reason) is { } invalid)
        {
            return OperationResult.Invalid<LeaveRequest>("CancellationReason", invalid);
        }

        var subject = SubjectOf(current);
        var result = current.Status switch
        {
            LeaveRequestStatus.Submitted => await engine.CancelPendingAsync(subject, reason, cancellationToken),
            LeaveRequestStatus.Approved => await engine.CancelApprovedAsync(subject, reason, cancellationToken),
            _ => OperationResult.Conflict<ApprovalInstance>("This leave request has already been declined or cancelled."),
        };
        return result.Status == OperationStatus.Succeeded
            ? OperationResult.Succeeded((await requests.GetAsync(id, cancellationToken))!)
            : Failed<LeaveRequest>(result);
    }

    public async Task<TransactionActions> ActionsForAsync(LeaveRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var subject = SubjectOf(request);
        return request.Status switch
        {
            LeaveRequestStatus.Draft => Actions(canSubmit: true, canEdit: true, canCancel: request.CreatedBy == currentUser.UserId),
            LeaveRequestStatus.Submitted when request.UploadBatchId is int batchId => Actions(false, false, false) with { Notice = InBatch(batchId) },
            LeaveRequestStatus.Submitted => await PendingActionsAsync(subject, request.CreatedBy, cancellationToken),
            LeaveRequestStatus.Approved => Actions(false, false, false, await engine.MayCancelApprovedAsync(subject, request.StartDate, cancellationToken)),
            _ => Actions(false, false, false),
        };
    }

    // ---- adjustments, encashments, opening balances ----------------------------------------------------------------

    public async Task<OperationResult<LeaveAdjustment>> SubmitAdjustmentAsync(int id, long version, bool mayCaptureOpeningBalances, CancellationToken cancellationToken)
    {
        var current = await adjustments.GetAsync(id, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveAdjustment>("The adjustment does not exist.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveAdjustment>(AdjustmentChanged);
        }

        if (!current.IsDraft)
        {
            return OperationResult.Conflict<LeaveAdjustment>("Only a draft adjustment can be submitted.");
        }

        if (current.AdjustmentType == LeaveAdjustmentType.OpeningBalance && !mayCaptureOpeningBalances)
        {
            return OperationResult.Conflict<LeaveAdjustment>("You do not have permission to submit opening balances (Platinum Leave - Capture Opening Balances).");
        }

        return await RunAsync(current.EmployeeId, async () =>
        {
            var fresh = await adjustments.GetAsync(id, cancellationToken);
            if (fresh is null || fresh.Version != version || !fresh.IsDraft)
            {
                return OperationResult.Conflict<LeaveAdjustment>(AdjustmentChanged);
            }

            var check = (await adjustmentService.CheckAsync(fresh.EmployeeId, fresh.Details, id, cancellationToken))!;
            if (Refused<LeaveAdjustment>(check) is { } refused)
            {
                return refused;
            }

            var submitted = await engine.SubmitAsync(SubjectOf(fresh), cancellationToken);
            return submitted.Status == OperationStatus.Succeeded
                ? OperationResult.Succeeded((await adjustments.GetAsync(id, cancellationToken))!)
                : Failed<LeaveAdjustment>(submitted);
        }, cancellationToken);
    }

    /// <summary>Saves changes: a draft as before; a submitted adjustment before its first approval, resubmitting it.</summary>
    public async Task<OperationResult<LeaveAdjustment>> UpdateAdjustmentAsync(
        int id,
        long version,
        LeaveAdjustmentDetails details,
        bool mayCaptureOpeningBalances,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);
        var current = await adjustments.GetAsync(id, cancellationToken);
        if (current is null || current.Status != LeaveRequestStatus.Submitted)
        {
            return await adjustmentService.UpdateDraftAsync(id, version, details, mayCaptureOpeningBalances, cancellationToken);
        }

        if (current.UploadBatchId is int batchId)
        {
            return OperationResult.Conflict<LeaveAdjustment>(InBatch(batchId));
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveAdjustment>(AdjustmentChanged);
        }

        if (details.AdjustmentType != current.AdjustmentType)
        {
            return OperationResult.Invalid<LeaveAdjustment>(nameof(LeaveAdjustmentDetails.AdjustmentType),
                "The adjustment type cannot change while it is awaiting approval. Cancel it and capture a new adjustment.");
        }

        if (current.AdjustmentType == LeaveAdjustmentType.OpeningBalance && !mayCaptureOpeningBalances)
        {
            return OperationResult.Conflict<LeaveAdjustment>("You do not have permission to edit opening balances (Platinum Leave - Capture Opening Balances).");
        }

        return await RunAsync(current.EmployeeId, async () =>
        {
            var fresh = await adjustments.GetAsync(id, cancellationToken);
            if (fresh is null || fresh.Version != version || fresh.Status != LeaveRequestStatus.Submitted)
            {
                return OperationResult.Conflict<LeaveAdjustment>(AdjustmentChanged);
            }

            var check = (await adjustmentService.CheckAsync(fresh.EmployeeId, details, id, cancellationToken))!;
            if (Refused<LeaveAdjustment>(check) is { } refused)
            {
                return refused;
            }

            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var updated = fresh.WithPendingChanges(details, check.Unit, userId, now);
            if (!await adjustments.TryUpdateAsync(updated, fresh, cancellationToken))
            {
                return OperationResult.Conflict<LeaveAdjustment>(AdjustmentChanged);
            }

            await adjustments.AddHistoryAsync(LeaveAdjustmentHistory.Capture(updated, LeaveRequestChangeType.Updated, "Edited while awaiting approval and resubmitted.", userId, now), cancellationToken);
            var resubmitted = await engine.ResubmitAsync(SubjectOf(fresh), cancellationToken);
            return resubmitted.Status == OperationStatus.Succeeded
                ? OperationResult.Succeeded((await adjustments.GetAsync(id, cancellationToken))!)
                : Failed<LeaveAdjustment>(resubmitted);
        }, cancellationToken);
    }

    /// <summary>Cancels a draft or a pending adjustment, only by its capturer (pending: until a level is approved). Approved ones are never cancelled.</summary>
    public async Task<OperationResult<LeaveAdjustment>> CancelAdjustmentAsync(
        int id,
        long version,
        string? reason,
        bool mayCaptureOpeningBalances,
        CancellationToken cancellationToken)
    {
        var current = await adjustments.GetAsync(id, cancellationToken);
        if (current is null || current.Status != LeaveRequestStatus.Submitted)
        {
            return await adjustmentService.CancelAsync(id, version, reason, mayCaptureOpeningBalances, cancellationToken);
        }

        if (current.UploadBatchId is int batchId)
        {
            return OperationResult.Conflict<LeaveAdjustment>(InBatch(batchId));
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveAdjustment>(AdjustmentChanged);
        }

        if (CheckReason(reason) is { } invalid)
        {
            return OperationResult.Invalid<LeaveAdjustment>("CancellationReason", invalid);
        }

        var result = await engine.CancelPendingAsync(SubjectOf(current), reason, cancellationToken);
        return result.Status == OperationStatus.Succeeded
            ? OperationResult.Succeeded((await adjustments.GetAsync(id, cancellationToken))!)
            : Failed<LeaveAdjustment>(result);
    }

    public async Task<TransactionActions> ActionsForAsync(LeaveAdjustment adjustment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        return adjustment.Status switch
        {
            LeaveRequestStatus.Draft => Actions(canSubmit: true, canEdit: true, canCancel: adjustment.CreatedBy == currentUser.UserId),
            LeaveRequestStatus.Submitted when adjustment.UploadBatchId is int batchId => Actions(false, false, false) with { Notice = InBatch(batchId) },
            LeaveRequestStatus.Submitted => await PendingActionsAsync(SubjectOf(adjustment), adjustment.CreatedBy, cancellationToken),
            _ => Actions(false, false, false),
        };
    }

    // ---- bulk upload batches -------------------------------------------------------------------------------------

    /// <summary>
    /// Submits a bulk-uploaded draft as part of batch <paramref name="uploadBatchId"/>, with every check of a single
    /// submission (every error and warning blocks) and its reservation, but without an approval run of its own: the
    /// batch's run decides it. Call inside <see cref="ApprovalEngine.RunSubmissionAsync{T}(IReadOnlyCollection{int}, Func{Task{OperationResult{T}}}, CancellationToken)"/>
    /// holding the employee's balance lock; a refusal is returned as field errors and the caller rolls back the whole batch.
    /// </summary>
    public async Task<OperationResult<object>> SubmitIntoBatchAsync(ApprovalSubjectRef draft, int uploadBatchId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var userId = currentUser.UserId;
        var comment = $"Submitted for approval in bulk upload batch BU-{uploadBatchId.ToString(System.Globalization.CultureInfo.InvariantCulture)}.";
        if (draft.IsRequest)
        {
            var fresh = await requests.GetAsync(draft.Id, cancellationToken);
            if (fresh is not { IsDraft: true, Source: LeaveRequestSource.BulkUpload })
            {
                return OperationResult.Conflict<object>(RequestChanged);
            }

            var check = (await capture.CheckAsync(fresh.EmployeeId, fresh.Details, fresh.Id, cancellationToken))!;
            if (Refused<object>(check) is { } refused)
            {
                return refused;
            }

            if (!SameDays(fresh, check.Evaluation.Calculation!))
            {
                return OperationResult.Invalid<object>(string.Empty, DaysChanged);
            }

            await requests.ReplaceAllocationsAsync(fresh.Id, check.Evaluation.Allocation!.Allocations, cancellationToken);
            var now = UtcNowToTheSecond();
            var submitted = fresh.SubmittedInBatch(uploadBatchId, userId, now);
            if (!await requests.TryUpdateAsync(submitted, fresh, cancellationToken))
            {
                return OperationResult.Conflict<object>(RequestChanged);
            }

            await requests.AddHistoryAsync(LeaveRequestHistory.Capture(submitted, LeaveRequestChangeType.Submitted, comment, userId, now), cancellationToken);
            return OperationResult.Succeeded<object>(submitted);
        }

        var adjustment = await adjustments.GetAsync(draft.Id, cancellationToken);
        if (adjustment is not { IsDraft: true, Source: LeaveAdjustmentSource.BulkUpload })
        {
            return OperationResult.Conflict<object>(AdjustmentChanged);
        }

        var adjustmentCheck = (await adjustmentService.CheckAsync(adjustment.EmployeeId, adjustment.Details, adjustment.Id, cancellationToken))!;
        if (Refused<object>(adjustmentCheck) is { } refusedAdjustment)
        {
            return refusedAdjustment;
        }

        var at = UtcNowToTheSecond();
        var changed = adjustment.SubmittedInBatch(uploadBatchId, userId, at);
        if (!await adjustments.TryUpdateAsync(changed, adjustment, cancellationToken))
        {
            return OperationResult.Conflict<object>(AdjustmentChanged);
        }

        await adjustments.AddHistoryAsync(LeaveAdjustmentHistory.Capture(changed, LeaveRequestChangeType.Submitted, comment, userId, at), cancellationToken);
        return OperationResult.Succeeded<object>(changed);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------

    private static string InBatch(int batchId) =>
        $"This transaction is part of bulk upload batch BU-{batchId.ToString(System.Globalization.CultureInfo.InvariantCulture)}: it is approved, declined or cancelled with the whole batch, not on its own.";

    private static ApprovalSubjectRef SubjectOf(LeaveRequest request) => new(ApprovalSubjects.TypeOf(request), request.Id);

    private static ApprovalSubjectRef SubjectOf(LeaveAdjustment adjustment) => new(ApprovalSubjects.TypeOf(adjustment), adjustment.Id);

    private async Task<OperationResult<T>> RunAsync<T>(int employeeId, Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await engine.RunSubmissionAsync(employeeId, work, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(LeaveCaptureService.ActiveDayIndex))
        {
            return OperationResult.Conflict<T>("Other leave was captured for some of these dates while you were working. Check the dates and try again.");
        }
        catch (UniqueConstraintViolationException)
        {
            return OperationResult.Conflict<T>("This transaction was submitted by someone else in the meantime. Reload it to see its current status.");
        }
    }

    /// <summary>Errors and warnings of a request all block submission.</summary>
    private static OperationResult<T>? Refused<T>(RequestSubmissionCheck check)
        where T : class
    {
        var evaluation = check.Evaluation;
        if (evaluation.Errors.Count > 0)
        {
            return OperationResult.Invalid<T>(evaluation.Errors);
        }

        if (evaluation.Warnings.Count > 0)
        {
            return OperationResult.Invalid<T>([.. evaluation.Warnings.Select(w => new FieldError(string.Empty, w))]);
        }

        return evaluation.Calculation is null || evaluation.Allocation is not { Succeeded: true }
            ? OperationResult.Invalid<T>(string.Empty, "The leave days or the balance could not be worked out, so the request cannot be submitted.")
            : null;
    }

    private static OperationResult<T>? Refused<T>(AdjustmentSubmissionCheck check)
        where T : class
    {
        if (check.Evaluation.Errors.Count > 0)
        {
            return OperationResult.Invalid<T>(check.Evaluation.Errors);
        }

        return check.Blocking.Count > 0
            ? OperationResult.Invalid<T>([.. check.Blocking.Select(b => new FieldError(string.Empty, b))])
            : null;
    }

    /// <summary>The stored days match a fresh calculation (dates and charged units).</summary>
    private static bool SameDays(LeaveRequest request, LeaveDayCalculation calculation)
    {
        var stored = request.Days.OrderBy(d => d.LeaveDate).Select(d => (d.LeaveDate, d.ChargedUnits, d.Exclusion)).ToList();
        var fresh = calculation.Days.OrderBy(d => d.Date).Select(d => (d.Date, d.ChargedUnits, d.Exclusion)).ToList();
        return stored.SequenceEqual(fresh);
    }

    /// <summary>A pending transaction: edited and cancelled only by its capturer, and only until a level is approved.</summary>
    private async Task<TransactionActions> PendingActionsAsync(ApprovalSubjectRef subject, int capturedBy, CancellationToken cancellationToken)
    {
        var editable = await PendingEditableAsync(subject, cancellationToken);
        return Actions(false, editable, editable && capturedBy == currentUser.UserId);
    }

    private async Task<bool> PendingEditableAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken) =>
        engine.ProcessingEnabled && await engine.IsEditableWhilePendingAsync(subject, cancellationToken);

    private TransactionActions Actions(bool canSubmit, bool canEdit, bool canCancel, bool canCancelApproved = false) =>
        new(canSubmit && engine.ProcessingEnabled, canEdit, canCancel, canCancelApproved, engine.ProcessingEnabled,
            engine.ProcessingEnabled ? null : ApprovalEngine.SubmissionOffMessage);

    private static string? CheckReason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Please Complete the Reason for Cancelation.";
        }

        return trimmed.Length > LeaveRequestDetails.CancellationReasonMaxLength
            ? $"The reason for cancellation cannot be longer than {LeaveRequestDetails.CancellationReasonMaxLength} characters."
            : null;
    }

    private static OperationResult<T> Failed<T>(OperationResult<ApprovalInstance> result)
        where T : class => new(result.Status, null, result.Errors, result.Message);

    private static string? MessageOf(string? message, IReadOnlyList<FieldError> errors) =>
        message ?? (errors.Count > 0 ? string.Join(" ", errors.Select(e => e.Message)) : null);

    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
