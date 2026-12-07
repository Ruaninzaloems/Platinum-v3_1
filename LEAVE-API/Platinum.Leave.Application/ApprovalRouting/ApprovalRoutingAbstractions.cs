using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.ApprovalRouting;

/// <summary>dbo.Leave_ApprovalInstance, Leave_ApprovalStep, Leave_ApprovalStepPosition and Leave_ApprovalEvent.</summary>
public interface IApprovalRepository
{
    /// <summary>A run with its steps and positions, tracked so <see cref="SaveAsync"/> writes its changes.</summary>
    Task<ApprovalInstance?> GetAsync(int instanceId, CancellationToken cancellationToken);

    /// <summary>The transaction's run that is not superseded (live or final), tracked; null when it was never submitted.</summary>
    Task<ApprovalInstance?> GetCurrentAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken);

    /// <summary>The highest round number of the transaction (0 when it has none).</summary>
    Task<short> GetLastRoundAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken);

    /// <summary>Every pending run with its steps and positions (read only).</summary>
    Task<IReadOnlyList<ApprovalInstance>> GetPendingAsync(CancellationToken cancellationToken);

    /// <summary>Pending runs that have at least one Unresolved step.</summary>
    Task<IReadOnlyList<int>> GetPendingWithUnresolvedAsync(CancellationToken cancellationToken);

    /// <summary>Every round of the transaction, oldest first, with steps and positions (read only).</summary>
    Task<IReadOnlyList<ApprovalInstance>> GetRoundsAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken);

    /// <summary>The transaction's approval log, oldest first.</summary>
    Task<IReadOnlyList<ApprovalEvent>> GetEventsAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken);

    /// <summary>The current (not superseded) runs of these requests and adjustments, with steps and positions (read only).</summary>
    Task<IReadOnlyList<ApprovalInstance>> GetCurrentRunsAsync(IReadOnlyCollection<int> requestIds, IReadOnlyCollection<int> adjustmentIds, CancellationToken cancellationToken);

    /// <summary>The current (not superseded) runs of these bulk upload batches (read only).</summary>
    Task<IReadOnlyList<ApprovalInstance>> GetCurrentBatchRunsAsync(IReadOnlyCollection<int> batchIds, CancellationToken cancellationToken);

    void Add(ApprovalInstance instance);

    /// <summary>
    /// Saves the run's changes and its new events. The run is written only while it still has the Version that was
    /// read (throws ConcurrencyConflictException otherwise); a unique index violation (a second live run) throws
    /// UniqueConstraintViolationException.
    /// </summary>
    Task SaveAsync(ApprovalInstance instance, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction (joining the caller's when there is one), committing only when it
    /// succeeds. With <paramref name="configurationLock"/> it first takes the approval-configuration lock SHARED, so
    /// routing never sees a half-saved configuration (configuration saves take it exclusively).
    /// </summary>
    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, bool configurationLock, CancellationToken cancellationToken)
        where T : class;
}

/// <summary>
/// Posts the balance movement of a finally approved transaction, in the approval's database transaction. While no
/// handler exists for a type, final approval of that type is refused and nothing is written.
/// </summary>
public interface IApprovalPostingHandler
{
    bool PostsFor(ApprovalTransactionType type);

    /// <summary>
    /// Writes the ledger entries of the approved transaction. Returns null when posted, or why it cannot be posted (the
    /// approval is then refused and rolled back; the approver can decline instead).
    /// </summary>
    Task<string?> PostAsync(ApprovalSubjectRef subject, int userId, CancellationToken cancellationToken);

    /// <summary>Reverses the ledger entries of an approved transaction that is cancelled (new negated rows).</summary>
    Task ReverseAsync(ApprovalSubjectRef subject, int userId, CancellationToken cancellationToken);
}

/// <summary>
/// Serialises the balance checks and postings of one employee: an exclusive, transaction-owned lock per employee, so two
/// submissions cannot spend the same balance. Lock order: the approval-configuration lock (shared) first, then this.
/// </summary>
public interface IEmployeeBalanceLock
{
    /// <summary>Takes the employee's lock until the surrounding database transaction ends (call inside one).</summary>
    Task AcquireAsync(int employeeId, CancellationToken cancellationToken);
}

/// <summary>
/// Configuration section "ApprovalProcessing". While <see cref="SubmissionEnabled"/> is off the engine refuses to start
/// runs and every approval action.
/// </summary>
public sealed class ApprovalProcessingOptions
{
    public const string SectionName = "ApprovalProcessing";

    public bool SubmissionEnabled { get; set; }
}

/// <summary>A transaction as the engine needs it.</summary>
/// <param name="EmployeeId">The transaction's employee; null for a bulk upload batch (see <see cref="BalanceEmployees"/>).</param>
/// <param name="CapturedOnBehalf">Captured by HR for the employee (HR or bulk-upload request, or any adjustment).</param>
/// <param name="FirstDate">The first leave date of a request, or the effective date of an adjustment.</param>
public sealed record ApprovalSubjectInfo(ApprovalSubjectRef Ref, int? EmployeeId, LeaveRequestStatus Status, bool CapturedOnBehalf, DateOnly FirstDate)
{
    /// <summary>The bulk upload batch a request or adjustment belongs to (it is then decided with the batch).</summary>
    public int? UploadBatchId { get; init; }

    /// <summary>A batch: the employees of its transactions, whose balances its decision changes.</summary>
    public IReadOnlyList<int> BatchEmployeeIds { get; init; } = [];

    /// <summary>
    /// The user who captured the transaction (or uploaded the batch): the only one who may cancel it, and only until a
    /// level has been approved.
    /// </summary>
    public int CapturedBy { get; init; }

    /// <summary>Every employee whose balance lock a decision on this transaction takes, ascending (no deadlocks).</summary>
    public IReadOnlyList<int> BalanceEmployees => EmployeeId is int employee ? [employee] : [.. BatchEmployeeIds.Distinct().Order()];
}

/// <summary>A change of the transaction row that follows an approval decision.</summary>
public enum SubjectTransition
{
    Submit,
    Approve,
    Decline,
    Cancel,

    /// <summary>Approved → Cancelled (leave requests only; the caller reverses the ledger).</summary>
    CancelApproved,
}

/// <summary>
/// The transaction rows (dbo.Leave_Request / dbo.Leave_Adjustment): read, and changed with their existing conditional
/// update and history, inside the caller's database transaction.
/// </summary>
public interface IApprovalSubjects
{
    Task<ApprovalSubjectInfo?> GetAsync(ApprovalSubjectRef subject, CancellationToken cancellationToken);

    /// <summary>
    /// Applies <paramref name="transition"/> only while the row still has the status it must come from; returns
    /// false when it changed meanwhile (the caller then rolls back).
    /// </summary>
    /// <param name="decisionBy">The approver whose action completed an approval; null when approved automatically.</param>
    Task<bool> TryApplyAsync(
        ApprovalSubjectRef subject,
        SubjectTransition transition,
        int userId,
        int? decisionBy,
        string? reason,
        string historyComment,
        DateTime now,
        CancellationToken cancellationToken);
}

// ---- read models ---------------------------------------------------------------------------------------------------

/// <summary>A pending transaction the signed-in user may action.</summary>
/// <param name="ViaPositionId">The position of the current level the user holds; null when only the override applies.</param>
public sealed record ApprovalQueueItem(
    int InstanceId,
    int Version,
    ApprovalSubjectRef Subject,
    int? EmployeeId,
    byte LevelNo,
    byte LevelCount,
    ApprovalStepStatus StepStatus,
    int? ViaPositionId,
    bool ViaActing,
    bool MayOverride,
    DateTime SubmittedDate);

/// <summary>Why a pending transaction is listed as an approval exception.</summary>
public enum ApprovalExceptionKind
{
    /// <summary>The current level is Unresolved (see the routing exception code).</summary>
    RoutingException,

    /// <summary>The current level is pending, but none of its positions has an independent holder today.</summary>
    NoIndependentHolder,

    /// <summary>
    /// An open level keeps a position that has since been disabled or made obsolete. It is NOT rerouted (positions are
    /// fixed once routed); a holder it still has may act; the configuration should be corrected or the Master Approver
    /// may intervene.
    /// </summary>
    DisabledPosition,
}

/// <summary>A pending transaction that needs attention (shown to 3300 users and the Master Approver).</summary>
/// <param name="PositionIds">The positions concerned (the disabled ones for <see cref="ApprovalExceptionKind.DisabledPosition"/>).</param>
public sealed record ApprovalExceptionItem(
    int InstanceId,
    int Version,
    ApprovalSubjectRef Subject,
    int? EmployeeId,
    byte LevelNo,
    ApprovalExceptionKind Kind,
    RoutingExceptionCode? Code,
    IReadOnlyList<int> PositionIds,
    string Message,
    DateTime SubmittedDate);

/// <summary>Every round of a transaction with its log.</summary>
public sealed record ApprovalHistory(IReadOnlyList<ApprovalInstance> Rounds, IReadOnlyList<ApprovalEvent> Events);
