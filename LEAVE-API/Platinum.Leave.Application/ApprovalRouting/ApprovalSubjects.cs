using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.BulkUploads;
using Platinum.Leave.Application.LeaveAdjustments;
using Platinum.Leave.Application.LeaveRequests;
using Platinum.Leave.Application.SchemeChanges;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveRequests;
using Platinum.Leave.Domain.SchemeChanges;

namespace Platinum.Leave.Application.ApprovalRouting;

/// <summary>
/// The four kinds of transaction behind the seven transaction types: leave requests, adjustments, bulk upload batches
/// and scheme changes.
/// Each change goes through the row's existing conditional update (it applies only while the row is still the version
/// read) and adds its history row; it never opens its own database transaction, so it commits or rolls back with the
/// approval action. A batch decision changes every transaction of the batch, then the batch itself.
/// </summary>
public sealed class ApprovalSubjects(
    ILeaveRequestRepository requests,
    ILeaveAdjustmentRepository adjustments,
    IUploadBatchRepository batches,
    Abstractions.IOperationProgress? operationProgress = null,
    ISchemeChangeRepository? schemeChanges = null) : IApprovalSubjects
{
    private readonly Abstractions.IOperationProgress progress = operationProgress ?? Abstractions.NoOperationProgress.Instance;

    /// <summary>The approval transaction type of a leave request (bulk-uploaded drafts use Capture Leave, decision 4).</summary>
    public static ApprovalTransactionType TypeOf(LeaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Source == LeaveRequestSource.SelfService ? ApprovalTransactionType.SelfService : ApprovalTransactionType.CaptureLeave;
    }

    public static ApprovalTransactionType TypeOf(LeaveAdjustment adjustment)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        return adjustment.AdjustmentType switch
        {
            LeaveAdjustmentType.OpeningBalance => ApprovalTransactionType.OpeningBalance,
            LeaveAdjustmentType.Encashment => ApprovalTransactionType.Encashment,
            _ => ApprovalTransactionType.Adjustment,
        };
    }

    /// <summary>The permission that lets users other than the uploader cancel a batch of this type.</summary>
    public static int UploadPermissionOf(UploadBatchType type) => type switch
    {
        UploadBatchType.LeaveRequests => LeavePermissions.CaptureLeave,
        UploadBatchType.OpeningBalances => LeavePermissions.OpeningBalances,
        _ => LeavePermissions.LeaveAdjustments,
    };

    public async Task<ApprovalSubjectInfo?> GetAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.IsBatch)
        {
            var batch = await batches.GetAsync(subject.Id, cancellationToken);
            if (batch is null)
            {
                return null;
            }

            var members = await batches.GetMembersAsync(batch.Id, cancellationToken);
            return new ApprovalSubjectInfo(subject, null, batch.Status, CapturedOnBehalf: true, DateOnly.FromDateTime(batch.SubmittedDate))
            {
                BatchEmployeeIds = [.. members.Select(m => m.EmployeeId).Distinct()],
                CapturedBy = batch.SubmittedBy,
            };
        }

        if (subject.IsSchemeChange)
        {
            var change = schemeChanges is null ? null : await schemeChanges.GetAsync(subject.Id, cancellationToken);
            return change is null
                ? null
                : new ApprovalSubjectInfo(subject, change.EmployeeId, change.Status, CapturedOnBehalf: true, change.EffectiveDate)
                {
                    CapturedBy = change.CreatedBy,
                };
        }

        if (subject.IsRequest)
        {
            var request = await requests.GetAsync(subject.Id, cancellationToken);
            return request is null || TypeOf(request) != subject.TransactionType
                ? null
                : new ApprovalSubjectInfo(subject, request.EmployeeId, request.Status, request.Source != LeaveRequestSource.SelfService, request.StartDate)
                {
                    UploadBatchId = request.UploadBatchId,
                    CapturedBy = request.CreatedBy,
                };
        }

        var adjustment = await adjustments.GetAsync(subject.Id, cancellationToken);
        return adjustment is null || TypeOf(adjustment) != subject.TransactionType
            ? null
            : new ApprovalSubjectInfo(subject, adjustment.EmployeeId, adjustment.Status, CapturedOnBehalf: true, adjustment.EffectiveDate)
            {
                UploadBatchId = adjustment.UploadBatchId,
                CapturedBy = adjustment.CreatedBy,
            };
    }

    public async Task<bool> TryApplyAsync(
        ApprovalSubjectRef subject,
        SubjectTransition transition,
        int userId,
        int? decisionBy,
        string? reason,
        string historyComment,
        DateTime now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (subject.IsBatch)
        {
            return await TryApplyBatchAsync(subject.Id, transition, userId, decisionBy, reason, historyComment, now, cancellationToken);
        }

        if (subject.IsSchemeChange)
        {
            return await TryApplySchemeChangeAsync(subject.Id, transition, userId, reason, historyComment, now, cancellationToken);
        }

        var from = transition switch
        {
            SubjectTransition.Submit => LeaveRequestStatus.Draft,
            SubjectTransition.CancelApproved => LeaveRequestStatus.Approved,
            _ => LeaveRequestStatus.Submitted,
        };
        var changeType = transition switch
        {
            SubjectTransition.Submit => LeaveRequestChangeType.Submitted,
            SubjectTransition.Approve => LeaveRequestChangeType.Approved,
            SubjectTransition.Decline => LeaveRequestChangeType.Declined,
            _ => LeaveRequestChangeType.Cancelled,
        };

        if (subject.IsRequest)
        {
            var current = await requests.GetAsync(subject.Id, cancellationToken);
            if (current is null || current.Status != from)
            {
                return false;
            }

            var updated = transition switch
            {
                SubjectTransition.Submit => current.Submitted(userId, now),
                SubjectTransition.Approve => current.ApprovedByWorkflow(decisionBy, userId, now),
                SubjectTransition.Decline => current.DeclinedByWorkflow(reason ?? string.Empty, userId, now),
                SubjectTransition.CancelApproved => current.CancelledAfterApproval(reason ?? string.Empty, userId, now),
                _ => current.CancelledWhilePending(reason ?? string.Empty, userId, now),
            };
            if (!await requests.TryUpdateAsync(updated, current, cancellationToken))
            {
                return false;
            }

            await requests.AddHistoryAsync(LeaveRequestHistory.Capture(updated, changeType, historyComment, userId, now), cancellationToken);
            return true;
        }

        var adjustment = await adjustments.GetAsync(subject.Id, cancellationToken);
        if (adjustment is null || adjustment.Status != from || transition == SubjectTransition.CancelApproved)
        {
            return false;
        }

        var changed = transition switch
        {
            SubjectTransition.Submit => adjustment.Submitted(userId, now),
            SubjectTransition.Approve => adjustment.ApprovedByWorkflow(decisionBy, userId, now),
            SubjectTransition.Decline => adjustment.DeclinedByWorkflow(reason ?? string.Empty, userId, now),
            _ => adjustment.Cancelled(reason ?? string.Empty, userId, now),
        };
        if (!await adjustments.TryUpdateAsync(changed, adjustment, cancellationToken))
        {
            return false;
        }

        await adjustments.AddHistoryAsync(LeaveAdjustmentHistory.Capture(changed, changeType, historyComment, userId, now), cancellationToken);
        return true;
    }

    /// <summary>
    /// Moves a scheme change with its approval. Approval only checks that it is still submitted: the posting
    /// (<see cref="SchemeChangePostingHandler"/>) splits the assignment and then marks it Approved with its new assignment,
    /// in the same database transaction (the database requires an approved change to have one). Approved changes are
    /// never cancelled.
    /// </summary>
    private async Task<bool> TryApplySchemeChangeAsync(
        int id,
        SubjectTransition transition,
        int userId,
        string? reason,
        string historyComment,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (schemeChanges is null)
        {
            return false;
        }

        var current = await schemeChanges.GetAsync(id, cancellationToken);
        var from = transition == SubjectTransition.Submit ? LeaveRequestStatus.Draft : LeaveRequestStatus.Submitted;
        if (current is null || current.Status != from || transition == SubjectTransition.CancelApproved)
        {
            return false;
        }

        if (transition == SubjectTransition.Approve)
        {
            return true;
        }

        var (changed, changeType) = transition switch
        {
            SubjectTransition.Submit => (current.Submitted(userId, now), SchemeChangeChangeType.Submitted),
            SubjectTransition.Decline => (current.DeclinedByWorkflow(reason ?? string.Empty, userId, now), SchemeChangeChangeType.Declined),
            _ => (current.Cancelled(string.IsNullOrWhiteSpace(reason) ? historyComment : reason, userId, now), SchemeChangeChangeType.Cancelled),
        };
        if (!await schemeChanges.TryUpdateAsync(changed, current, cancellationToken))
        {
            return false;
        }

        await schemeChanges.AddHistoryAsync(SchemeChangeHistory.Capture(changed, changeType, null, reason ?? historyComment, userId, now), cancellationToken);
        return true;
    }

    /// <summary>
    /// Approves, declines or cancels every transaction of the batch (each with its own history row naming the batch),
    /// then the batch. A batch is created submitted, so it is never submitted here.
    /// </summary>
    private async Task<bool> TryApplyBatchAsync(
        int batchId,
        SubjectTransition transition,
        int userId,
        int? decisionBy,
        string? reason,
        string historyComment,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (transition is SubjectTransition.Submit or SubjectTransition.CancelApproved)
        {
            return false;
        }

        var batch = await batches.GetAsync(batchId, cancellationToken);
        if (batch is null || batch.Status != LeaveRequestStatus.Submitted)
        {
            return false;
        }

        var comment = $"Bulk upload batch {batch.DocumentNumber}: {historyComment}";
        var members = await batches.GetMembersAsync(batchId, cancellationToken);
        var phase = transition switch
        {
            SubjectTransition.Approve => $"Approving the transactions of {batch.DocumentNumber}",
            SubjectTransition.Decline => $"Declining the transactions of {batch.DocumentNumber}",
            _ => $"Cancelling the transactions of {batch.DocumentNumber}",
        };
        for (var index = 0; index < members.Count; index++)
        {
            var member = members[index];
            progress.Report(phase, index, members.Count);
            if (!await TryApplyAsync(member.Subject, transition, userId, decisionBy, reason, comment, now, cancellationToken))
            {
                return false;
            }
        }

        switch (transition)
        {
            case SubjectTransition.Approve:
                batch.Approve(decisionBy, userId, now);
                break;
            case SubjectTransition.Decline:
                batch.Decline(reason ?? string.Empty, userId, now);
                break;
            default:
                batch.Cancel(reason ?? string.Empty, userId, now);
                break;
        }

        await batches.SaveChangesAsync(cancellationToken);
        return true;
    }
}
