using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;

namespace Platinum.Leave.Domain.Notifications;

/// <summary>What a notification tells its recipient (dbo.Leave_Notification.Kind).</summary>
public enum NotificationKind : byte
{
    /// <summary>Confirmation that a transaction was submitted (employee, and the capturer when captured on their behalf).</summary>
    Submitted = 1,

    /// <summary>A level became actionable: its position holders are asked to approve.</summary>
    ApprovalRequested = 2,

    Approved = 3,
    Declined = 4,
    Cancelled = 5,

    /// <summary>The current level is still pending after Approval Reminder After (then every Reminder Interval) days.</summary>
    Reminder = 6,

    /// <summary>The current level is still pending after Escalation Duration days: the next level (or Master Approver) is told.</summary>
    Escalation = 7,
}

public enum NotificationChannel : byte
{
    Email = 1,
    Sms = 2,
}

public enum NotificationRecipientRole : byte
{
    /// <summary>The employee the transaction belongs to (reached through the employee master's communication methods).</summary>
    Employee = 1,

    /// <summary>A holder of a position of the level concerned.</summary>
    Approver = 2,

    /// <summary>The user who captured the transaction for the employee (HR), or uploaded the batch.</summary>
    Capturer = 3,

    /// <summary>Escalation: a holder of a position of the level after the overdue one.</summary>
    NextLevelApprover = 4,

    /// <summary>Escalation from the last level (or when the next level has no holder): the Master Approver position's holder.</summary>
    MasterApprover = 5,
}

public enum NotificationStatus : byte
{
    Pending = 1,

    /// <summary>Claimed by a worker; returns to the queue if the worker stops before finishing (stale claim).</summary>
    Sending = 2,

    Sent = 3,

    /// <summary>Given up: a permanent rejection, or <see cref="LeaveNotification.MaxAttempts"/> failed attempts.</summary>
    Failed = 4,

    /// <summary>Recorded but never sent: no usable address, or the employee's communication methods exclude the channel.</summary>
    Skipped = 5,
}

/// <summary>
/// One email or SMS to one recipient (dbo.Leave_Notification): the outbox row and its delivery log. The content is
/// rendered when the row is generated, so what was sent can always be read back.
/// </summary>
public sealed class LeaveNotification
{
    public const int DedupeKeyMaxLength = 200;
    public const int NameMaxLength = 200;
    public const int AddressMaxLength = 200;
    public const int SubjectMaxLength = 200;
    public const int SkipReasonMaxLength = 200;
    public const int ErrorMaxLength = 1000;
    public const int DocumentNumberMaxLength = 20;
    public const int MaxAttempts = 5;

    /// <summary>Waits before attempts 2-5 after a failure.</summary>
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(4)];

    private LeaveNotification()
    {
    }

    public long Id { get; private set; }

    public string DedupeKey { get; private set; } = string.Empty;

    public NotificationKind Kind { get; private set; }

    public NotificationChannel Channel { get; private set; }

    public NotificationRecipientRole RecipientRole { get; private set; }

    public int? RecipientEmployeeId { get; private set; }

    public int? RecipientUserId { get; private set; }

    public string? RecipientName { get; private set; }

    public string? Address { get; private set; }

    public string Subject { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public ApprovalTransactionType TransactionType { get; private set; }

    public int? LeaveRequestId { get; private set; }

    public int? LeaveAdjustmentId { get; private set; }

    public int? UploadBatchId { get; private set; }

    public string DocumentNumber { get; private set; } = string.Empty;

    public long? ApprovalEventId { get; private set; }

    public int? ApprovalStepId { get; private set; }

    public NotificationStatus Status { get; private set; }

    public string? SkipReason { get; private set; }

    public byte Attempts { get; private set; }

    public DateTime? NextAttemptDate { get; private set; }

    public DateTime? ClaimedDate { get; private set; }

    public string? LastError { get; private set; }

    public string? DeliveredTo { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public DateTime? SentDate { get; private set; }

    /// <summary>A notification to send (<paramref name="skipReason"/> null) or one recorded as skipped.</summary>
    public static LeaveNotification Create(
        string dedupeKey,
        NotificationKind kind,
        NotificationChannel channel,
        NotificationRecipientRole role,
        int? recipientEmployeeId,
        int? recipientUserId,
        string? recipientName,
        string? address,
        string? skipReason,
        string subject,
        string body,
        ApprovalSubjectRef transaction,
        long? approvalEventId,
        int? approvalStepId,
        DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dedupeKey);
        ArgumentNullException.ThrowIfNull(transaction);
        if (skipReason is null && string.IsNullOrWhiteSpace(address))
        {
            throw new ArgumentException("A notification to send needs an address.", nameof(address));
        }

        return new LeaveNotification
        {
            DedupeKey = Truncate(dedupeKey, DedupeKeyMaxLength),
            Kind = kind,
            Channel = channel,
            RecipientRole = role,
            RecipientEmployeeId = recipientEmployeeId,
            RecipientUserId = recipientUserId,
            RecipientName = recipientName is null ? null : Truncate(recipientName, NameMaxLength),
            Address = string.IsNullOrWhiteSpace(address) ? null : Truncate(address.Trim(), AddressMaxLength),
            SkipReason = skipReason is null ? null : Truncate(skipReason, SkipReasonMaxLength),
            Status = skipReason is null ? NotificationStatus.Pending : NotificationStatus.Skipped,
            Subject = Truncate(subject, SubjectMaxLength),
            Body = body,
            TransactionType = transaction.TransactionType,
            LeaveRequestId = transaction.LeaveRequestId,
            LeaveAdjustmentId = transaction.LeaveAdjustmentId,
            UploadBatchId = transaction.UploadBatchId,
            DocumentNumber = Truncate(transaction.DocumentNumber, DocumentNumberMaxLength),
            ApprovalEventId = approvalEventId,
            ApprovalStepId = approvalStepId,
            CreatedDate = now,
        };
    }

    public void MarkSent(string deliveredTo, DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deliveredTo);
        Attempts++;
        Status = NotificationStatus.Sent;
        DeliveredTo = Truncate(deliveredTo, AddressMaxLength);
        SentDate = now;
        NextAttemptDate = null;
        LastError = null;
    }

    /// <summary>Records a failed attempt: retried later with back-off, or given up when permanent or out of attempts.</summary>
    public void MarkFailed(string error, bool permanent, DateTime now)
    {
        Attempts++;
        LastError = Truncate(string.IsNullOrWhiteSpace(error) ? "Unknown error." : error, ErrorMaxLength);
        if (permanent || Attempts >= MaxAttempts)
        {
            Status = NotificationStatus.Failed;
            NextAttemptDate = null;
            return;
        }

        Status = NotificationStatus.Pending;
        NextAttemptDate = now + Backoff[Math.Min(Attempts - 1, Backoff.Length - 1)];
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
