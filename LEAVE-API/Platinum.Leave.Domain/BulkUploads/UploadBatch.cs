using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Domain.BulkUploads;

/// <summary>What a bulk upload file holds (dbo.Leave_UploadBatch.UploadType); each type has its own template.</summary>
public enum UploadBatchType : byte
{
    LeaveRequests = 1,
    OpeningBalances = 2,
    Adjustments = 3,
    Encashments = 4,
}

/// <summary>
/// A bulk upload file approved as one (dbo.Leave_UploadBatch, docs/bulk-upload-batch-approval-design.md), shown as
/// BU-{Id}. It is created Submitted with all its transactions, and approved, declined or cancelled as a whole by its
/// approval run (transaction type 6). Status uses the transaction codes: 2 Submitted, 3 Approved, 4 Declined, 5
/// Cancelled. <see cref="Version"/> is the concurrency token every change increments.
/// </summary>
public sealed class UploadBatch
{
    public const int FileNameMaxLength = 255;
    public const int CommentMaxLength = 500;
    public const int DecisionReasonMaxLength = 500;
    public const int CancellationReasonMaxLength = 100;

    private UploadBatch()
    {
    }

    public int Id { get; private set; }

    public UploadBatchType UploadType { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    /// <summary>The number of transactions in the batch.</summary>
    public int LineCount { get; private set; }

    public string? Comment { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    /// <summary>User_UserDetail.User_ID of the uploader.</summary>
    public int SubmittedBy { get; private set; }

    public DateTime SubmittedDate { get; private set; }

    public int? DecisionBy { get; private set; }

    public DateTime? DecisionDate { get; private set; }

    public string? DecisionReason { get; private set; }

    public int? CancelledBy { get; private set; }

    public DateTime? CancelledDate { get; private set; }

    public string? CancellationReason { get; private set; }

    public int Version { get; private set; }

    public string DocumentNumber => $"BU-{Id}";

    public static UploadBatch Create(UploadBatchType type, string fileName, int lineCount, string? comment, int submittedBy, DateTime now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lineCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(submittedBy);
        var name = string.IsNullOrWhiteSpace(fileName) ? "upload.xlsx" : fileName.Trim();
        return new UploadBatch
        {
            UploadType = type,
            FileName = name.Length > FileNameMaxLength ? name[..FileNameMaxLength] : name,
            LineCount = lineCount,
            Comment = string.IsNullOrWhiteSpace(comment) ? null : Truncate(comment.Trim(), CommentMaxLength),
            Status = LeaveRequestStatus.Submitted,
            SubmittedBy = submittedBy,
            SubmittedDate = now,
            Version = 1,
        };
    }

    /// <param name="decisionBy">The approver whose action completed the approval; null when approved automatically.</param>
    public void Approve(int? decisionBy, int userId, DateTime now)
    {
        RequireSubmitted();
        Status = LeaveRequestStatus.Approved;
        DecisionBy = decisionBy ?? userId;
        DecisionDate = now;
        Version++;
    }

    public void Decline(string reason, int userId, DateTime now)
    {
        RequireSubmitted();
        Status = LeaveRequestStatus.Declined;
        DecisionBy = userId;
        DecisionDate = now;
        DecisionReason = Truncate(string.IsNullOrWhiteSpace(reason) ? "Declined." : reason.Trim(), DecisionReasonMaxLength);
        Version++;
    }

    public void Cancel(string reason, int userId, DateTime now)
    {
        RequireSubmitted();
        Status = LeaveRequestStatus.Cancelled;
        CancelledBy = userId;
        CancelledDate = now;
        CancellationReason = Truncate(string.IsNullOrWhiteSpace(reason) ? "Cancelled." : reason.Trim(), CancellationReasonMaxLength);
        Version++;
    }

    private void RequireSubmitted()
    {
        if (Status != LeaveRequestStatus.Submitted)
        {
            throw new InvalidOperationException("Only a batch awaiting approval can be decided or cancelled.");
        }
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}
