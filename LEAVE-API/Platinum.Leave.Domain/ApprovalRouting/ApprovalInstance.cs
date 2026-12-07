using Platinum.Leave.Domain.ApprovalWorkflows;

namespace Platinum.Leave.Domain.ApprovalRouting;

/// <summary>
/// The transaction an approval run belongs to: a Leave Request (types 1, 2), a Leave Adjustment (3, 4, 5), a bulk
/// upload batch (6) or a scheme change (7).
/// </summary>
public sealed record ApprovalSubjectRef(ApprovalTransactionType TransactionType, int Id)
{
    public bool IsRequest => TransactionType is ApprovalTransactionType.CaptureLeave or ApprovalTransactionType.SelfService;

    public bool IsBatch => TransactionType == ApprovalTransactionType.BulkUpload;

    public bool IsSchemeChange => TransactionType == ApprovalTransactionType.SchemeChange;

    public bool IsAdjustment => !IsRequest && !IsBatch && !IsSchemeChange;

    public int? LeaveRequestId => IsRequest ? Id : null;

    public int? LeaveAdjustmentId => IsAdjustment ? Id : null;

    public int? UploadBatchId => IsBatch ? Id : null;

    public int? SchemeChangeId => IsSchemeChange ? Id : null;

    public string DocumentNumber => IsRequest ? $"LR-{Id}" : IsBatch ? $"BU-{Id}" : IsSchemeChange ? $"SC-{Id}" : $"LA-{Id}";
}

/// <summary>
/// One approval run (round) of one transaction (dbo.Leave_ApprovalInstance) with its steps. Only <see cref="ApprovalRun"/>
/// changes it. <see cref="Version"/> is the concurrency token every action increments: an action saves only while the
/// row still has the version it read, so two actions can never both succeed.
/// </summary>
public sealed class ApprovalInstance
{
    private readonly List<ApprovalStep> steps = [];
    private readonly List<ApprovalEvent> newEvents = [];

    private ApprovalInstance()
    {
    }

    public int Id { get; private set; }

    public ApprovalTransactionType TransactionType { get; private set; }

    public int? LeaveRequestId { get; private set; }

    public int? LeaveAdjustmentId { get; private set; }

    /// <summary>dbo.Leave_UploadBatch.Id (transaction type 6 only).</summary>
    public int? UploadBatchId { get; private set; }

    /// <summary>dbo.Leave_SchemeChange.Id (transaction type 7 only).</summary>
    public int? SchemeChangeId { get; private set; }

    public short RoundNo { get; private set; }

    /// <summary>The employee the transaction belongs to (null for a bulk upload batch, which has many).</summary>
    public int? EmployeeId { get; private set; }

    /// <summary>
    /// Who may never action this run (the self-approval rule): the employee of a transaction, or the employee linked to
    /// the user who uploaded a batch (null when that user is not an employee). For a batch it is not stored on the run;
    /// the repository sets it when the run is loaded (<see cref="UseBatchRequester"/>).
    /// </summary>
    public int? RequesterEmployeeId => UploadBatchId is null ? EmployeeId : batchRequester;

    private int? batchRequester;

    /// <summary>Sets the uploader's employee of a batch run after it is loaded (see <see cref="RequesterEmployeeId"/>).</summary>
    public void UseBatchRequester(int? employeeId)
    {
        if (UploadBatchId is null)
        {
            throw new InvalidOperationException("Only a bulk upload run has a separate requester.");
        }

        batchRequester = employeeId;
    }

    public ApprovalMethod Method { get; private set; }

    public byte? OrganogramLevels { get; private set; }

    public int? WorkflowId { get; private set; }

    public int? WorkflowVersion { get; private set; }

    public string? WorkflowName { get; private set; }

    public WorkflowMatch? WorkflowMatch { get; private set; }

    public int? EmployeePositionId { get; private set; }

    public int? DepartmentId { get; private set; }

    public int? DivisionId { get; private set; }

    public DateOnly HierarchyDate { get; private set; }

    public ApprovalInstanceStatus Status { get; private set; }

    public ApprovalOutcome? Outcome { get; private set; }

    public byte LevelCount { get; private set; }

    public byte? CurrentLevelNo { get; private set; }

    public int Version { get; private set; }

    public int SubmittedBy { get; private set; }

    public DateTime SubmittedDate { get; private set; }

    public int? CompletedBy { get; private set; }

    public DateTime? CompletedDate { get; private set; }

    public IReadOnlyList<ApprovalStep> Steps => steps;

    /// <summary>Events recorded by the current action, not yet saved (the log itself is read separately).</summary>
    public IReadOnlyList<ApprovalEvent> NewEvents => newEvents;

    public ApprovalSubjectRef Subject => new(TransactionType, LeaveRequestId ?? LeaveAdjustmentId ?? UploadBatchId ?? SchemeChangeId ?? 0);

    public bool IsPending => Status == ApprovalInstanceStatus.Pending;

    public ApprovalStep? CurrentStep => CurrentLevelNo is byte level ? StepAt(level) : null;

    /// <summary>A person approved a level: editing (and supersession) is no longer allowed.</summary>
    public bool HasHumanApproval => steps.Any(s => s.Status == ApprovalStepStatus.Approved);

    public ApprovalStep? StepAt(int levelNo) => steps.FirstOrDefault(s => s.LevelNo == levelNo);

    /// <param name="employeeId">The transaction's employee; for a batch, the uploader's employee (the requester).</param>
    internal static ApprovalInstance Create(
        ApprovalSubjectRef subject,
        short roundNo,
        int? employeeId,
        ApprovalMethod method,
        byte? organogramLevels,
        DateOnly hierarchyDate,
        int submittedBy,
        DateTime now) => new()
        {
            TransactionType = subject.TransactionType,
            LeaveRequestId = subject.LeaveRequestId,
            LeaveAdjustmentId = subject.LeaveAdjustmentId,
            UploadBatchId = subject.UploadBatchId,
            SchemeChangeId = subject.SchemeChangeId,
            RoundNo = roundNo,
            EmployeeId = subject.IsBatch ? null : employeeId,
            batchRequester = subject.IsBatch ? employeeId : null,
            Method = method,
            OrganogramLevels = method == ApprovalMethod.Organogram ? organogramLevels : null,
            HierarchyDate = hierarchyDate,
            Status = ApprovalInstanceStatus.Pending,
            CurrentLevelNo = 1,
            LevelCount = 1,
            Version = 1,
            SubmittedBy = submittedBy,
            SubmittedDate = now,
        };

    internal void SetEmployeePosition(int positionId, int? departmentId, int? divisionId)
    {
        EmployeePositionId = positionId;
        DepartmentId = departmentId;
        DivisionId = divisionId;
    }

    /// <summary>Fills the configured workflow snapshot (only ever from empty: it is never re-resolved).</summary>
    internal void SetWorkflow(ApprovalWorkflow workflow, WorkflowMatch match)
    {
        if (WorkflowId is not null)
        {
            throw new InvalidOperationException("The workflow of an approval run is never re-resolved.");
        }

        WorkflowId = workflow.Id;
        WorkflowVersion = workflow.Version;
        WorkflowName = workflow.Name;
        WorkflowMatch = match;
    }

    internal ApprovalStep AddStep(byte levelNo, ApprovalStepRole role)
    {
        var step = ApprovalStep.Create(this, levelNo, role);
        steps.Add(step);
        LevelCount = (byte)Math.Max(steps.Count, 1);
        return step;
    }

    internal void MoveTo(byte levelNo) => CurrentLevelNo = levelNo;

    internal void Finish(ApprovalInstanceStatus status, ApprovalOutcome? outcome, int? completedBy, DateTime now)
    {
        Status = status;
        Outcome = outcome;
        CurrentLevelNo = null;
        CompletedBy = completedBy;
        CompletedDate = now;
    }

    /// <summary>Every action increments the version; saving checks the version that was read.</summary>
    internal void Touch() => Version++;

    internal void Record(ApprovalEvent approvalEvent) => newEvents.Add(approvalEvent);

    public void ClearNewEvents() => newEvents.Clear();
}

/// <summary>One approval level of a run (dbo.Leave_ApprovalStep) with the positions routed to it.</summary>
public sealed class ApprovalStep
{
    public const int ExceptionMessageMaxLength = 500;
    public const int CommentMaxLength = 1000;

    private readonly List<ApprovalStepPosition> positions = [];

    private ApprovalStep()
    {
    }

    public int Id { get; private set; }

    public int InstanceId { get; private set; }

    public ApprovalInstance? Instance { get; private set; }

    public byte LevelNo { get; private set; }

    public ApprovalStepRole RequiredRole { get; private set; }

    public ApprovalStepStatus Status { get; private set; }

    public int? SearchFromPositionId { get; private set; }

    public RoutingExceptionCode? ExceptionCode { get; private set; }

    public string? ExceptionMessage { get; private set; }

    public DateTime? RoutedDate { get; private set; }

    public DateTime? LastRoutingAttempt { get; private set; }

    public DateTime? ActivatedDate { get; private set; }

    public DateTime? ClosedDate { get; private set; }

    public int? ActionedByUserId { get; private set; }

    public int? ActionedByEmployeeId { get; private set; }

    public int? ActionedViaPositionId { get; private set; }

    public bool? ActionedAsActing { get; private set; }

    public string? Comment { get; private set; }

    public IReadOnlyList<ApprovalStepPosition> Positions => positions;

    public bool IsRouted => positions.Count > 0;

    /// <summary>Waiting, Pending or Unresolved.</summary>
    public bool IsOpen => Status is ApprovalStepStatus.Waiting or ApprovalStepStatus.Pending or ApprovalStepStatus.Unresolved;

    internal static ApprovalStep Create(ApprovalInstance instance, byte levelNo, ApprovalStepRole role) => new()
    {
        Instance = instance,
        LevelNo = levelNo,
        RequiredRole = role,
        Status = ApprovalStepStatus.Waiting,
    };

    internal void SetSearchFrom(int positionId) => SearchFromPositionId = positionId;

    internal void AssignPositions(IEnumerable<(int PositionId, string Description)> routed, bool byRetry, DateTime now)
    {
        if (IsRouted)
        {
            throw new InvalidOperationException("A routed step is never re-routed.");
        }

        foreach (var (positionId, description) in routed)
        {
            positions.Add(ApprovalStepPosition.Create(this, positionId, description, byRetry, now));
        }

        RoutedDate = now;
        ExceptionCode = null;
        ExceptionMessage = null;
        if (Status == ApprovalStepStatus.Unresolved)
        {
            Status = ApprovalStepStatus.Waiting;
        }
    }

    internal void MarkUnresolved(RoutingExceptionCode code, string message, DateTime now)
    {
        Status = ApprovalStepStatus.Unresolved;
        ExceptionCode = code;
        ExceptionMessage = Truncate(message, ExceptionMessageMaxLength);
        LastRoutingAttempt = now;
    }

    internal void NoteRoutingAttempt(DateTime now) => LastRoutingAttempt = now;

    internal void Activate(DateTime now)
    {
        Status = ApprovalStepStatus.Pending;
        ActivatedDate ??= now;
        ExceptionCode = null;
        ExceptionMessage = null;
    }

    internal void MarkActivatedAt(DateTime now) => ActivatedDate ??= now;

    internal void Approve(int userId, int employeeId, int positionId, bool acting, string? comment, DateTime now)
    {
        Close(ApprovalStepStatus.Approved, now);
        SetActor(userId, employeeId, positionId, acting, comment);
    }

    internal void Decline(int userId, int employeeId, int positionId, bool acting, string reason, DateTime now)
    {
        Close(ApprovalStepStatus.Declined, now);
        SetActor(userId, employeeId, positionId, acting, reason);
    }

    internal void Skip(ApprovalStepStatus skipStatus, DateTime now) => Close(skipStatus, now);

    internal void Withdraw(DateTime now) => Close(ApprovalStepStatus.Withdrawn, now);

    private void Close(ApprovalStepStatus status, DateTime now)
    {
        Status = status;
        ClosedDate = now;
        ExceptionCode = null;
        ExceptionMessage = null;
    }

    private void SetActor(int userId, int employeeId, int positionId, bool acting, string? comment)
    {
        ActionedByUserId = userId;
        ActionedByEmployeeId = employeeId;
        ActionedViaPositionId = positionId;
        ActionedAsActing = acting;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : Truncate(comment.Trim(), CommentMaxLength);
    }

    internal static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
}

/// <summary>A position authorised for a step (dbo.Leave_ApprovalStepPosition): insert-only history.</summary>
public sealed class ApprovalStepPosition
{
    public const int DescriptionMaxLength = 200;

    private ApprovalStepPosition()
    {
    }

    public int StepId { get; private set; }

    public ApprovalStep? Step { get; private set; }

    public int PositionId { get; private set; }

    public string PositionDescription { get; private set; } = string.Empty;

    public DateTime AssignedDate { get; private set; }

    public bool AssignedByRetry { get; private set; }

    internal static ApprovalStepPosition Create(ApprovalStep step, int positionId, string description, bool byRetry, DateTime now) => new()
    {
        Step = step,
        PositionId = positionId,
        PositionDescription = ApprovalStep.Truncate(string.IsNullOrWhiteSpace(description) ? $"Position {positionId}" : description.Trim(), DescriptionMaxLength),
        AssignedDate = now,
        AssignedByRetry = byRetry,
    };
}

/// <summary>An entry of the append-only approval log (dbo.Leave_ApprovalEvent).</summary>
public sealed class ApprovalEvent
{
    public const int TextMaxLength = 1000;

    private ApprovalEvent()
    {
    }

    public long Id { get; private set; }

    public Guid ChangeSetId { get; private set; }

    public int InstanceId { get; private set; }

    public ApprovalInstance? Instance { get; private set; }

    public int? StepId { get; private set; }

    public ApprovalStep? Step { get; private set; }

    public byte? LevelNo { get; private set; }

    public ApprovalEventType EventType { get; private set; }

    public ApprovalTransactionType TransactionType { get; private set; }

    public int? LeaveRequestId { get; private set; }

    public int? LeaveAdjustmentId { get; private set; }

    public int? UploadBatchId { get; private set; }

    public int? SchemeChangeId { get; private set; }

    public int? ActorUserId { get; private set; }

    public int? ActorEmployeeId { get; private set; }

    public int? ActorPositionId { get; private set; }

    public bool? ActorIsActing { get; private set; }

    public bool IsMasterApprover { get; private set; }

    public string? PositionIds { get; private set; }

    public string? Detail { get; private set; }

    public string? Comment { get; private set; }

    public byte? PreviousInstanceStatus { get; private set; }

    public byte? NewInstanceStatus { get; private set; }

    public byte? PreviousTransactionStatus { get; private set; }

    public byte? NewTransactionStatus { get; private set; }

    public DateTime OccurredAt { get; private set; }

    internal static ApprovalEvent Create(
        Guid changeSetId,
        ApprovalInstance instance,
        ApprovalStep? step,
        ApprovalEventType type,
        DateTime now,
        EventActor? actor = null,
        IEnumerable<int>? positionIds = null,
        string? detail = null,
        string? comment = null) => new()
        {
            ChangeSetId = changeSetId,
            Instance = instance,
            Step = step,
            LevelNo = step?.LevelNo,
            EventType = type,
            TransactionType = instance.TransactionType,
            LeaveRequestId = instance.LeaveRequestId,
            LeaveAdjustmentId = instance.LeaveAdjustmentId,
            UploadBatchId = instance.UploadBatchId,
            SchemeChangeId = instance.SchemeChangeId,
            ActorUserId = actor?.UserId,
            ActorEmployeeId = actor?.EmployeeId,
            ActorPositionId = actor?.PositionId,
            ActorIsActing = actor?.PositionId is null ? null : actor.IsActing,
            IsMasterApprover = actor?.IsMasterApprover ?? false,
            PositionIds = positionIds is null ? null : ApprovalStep.Truncate(string.Join(",", positionIds), TextMaxLength),
            Detail = string.IsNullOrWhiteSpace(detail) ? null : ApprovalStep.Truncate(detail, TextMaxLength),
            Comment = string.IsNullOrWhiteSpace(comment) ? null : ApprovalStep.Truncate(comment.Trim(), TextMaxLength),
            OccurredAt = now,
        };

    internal ApprovalEvent WithInstanceStatus(ApprovalInstanceStatus? previous, ApprovalInstanceStatus? next)
    {
        PreviousInstanceStatus = (byte?)previous;
        NewInstanceStatus = (byte?)next;
        return this;
    }

    internal ApprovalEvent WithTransactionStatus(byte? previous, byte? next)
    {
        PreviousTransactionStatus = previous;
        NewTransactionStatus = next;
        return this;
    }
}

/// <summary>Who performed an action recorded in the log; null on system events.</summary>
/// <param name="EmployeeId">Null for a user who is not an employee (e.g. an HR cancellation).</param>
/// <param name="PositionId">The position acted through (a step position, or the Master Approver position).</param>
public sealed record EventActor(int UserId, int? EmployeeId, int? PositionId, bool IsActing, bool IsMasterApprover);
