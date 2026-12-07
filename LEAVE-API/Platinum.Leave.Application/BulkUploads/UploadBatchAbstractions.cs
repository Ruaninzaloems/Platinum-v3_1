using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.BulkUploads;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.BulkUploads;

/// <summary>A transaction of a batch: its reference and its employee.</summary>
public sealed record UploadBatchMember(ApprovalSubjectRef Subject, int EmployeeId);

/// <summary>A batch in a list.</summary>
/// <param name="TotalUnits">The units of all its transactions (signed for adjustments).</param>
public sealed record UploadBatchSummary(
    int Id,
    UploadBatchType UploadType,
    string FileName,
    int LineCount,
    int EmployeeCount,
    decimal TotalUnits,
    LeaveRequestStatus Status,
    int SubmittedBy,
    DateTime SubmittedDate,
    DateTime? DecisionDate);

/// <summary>dbo.Leave_UploadBatch and the transactions linked to a batch (UploadBatchId on requests and adjustments).</summary>
public interface IUploadBatchRepository
{
    /// <summary>The batch, tracked: a change saved by <see cref="SaveChangesAsync"/> applies only over the version read.</summary>
    Task<UploadBatch?> GetAsync(int id, CancellationToken cancellationToken);

    void Add(UploadBatch batch);

    /// <summary>Saves added and changed batches; a batch changed meanwhile throws ConcurrencyConflictException.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>The batch's leave requests and adjustments, in document order.</summary>
    Task<IReadOnlyList<UploadBatchMember>> GetMembersAsync(int batchId, CancellationToken cancellationToken);

    /// <summary>The user who uploaded each batch (for the self-approval rule of its approval run).</summary>
    Task<IReadOnlyDictionary<int, int>> GetUploadersAsync(IReadOnlyCollection<int> batchIds, CancellationToken cancellationToken);

    /// <summary>Batches, newest first.</summary>
    Task<IReadOnlyList<UploadBatchSummary>> SearchAsync(IReadOnlyCollection<int>? batchIds, CancellationToken cancellationToken);
}
