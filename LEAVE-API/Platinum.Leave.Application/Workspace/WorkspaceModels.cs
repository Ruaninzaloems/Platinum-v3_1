using Platinum.Leave.Domain.ApprovalRouting;
using Platinum.Leave.Domain.ApprovalWorkflows;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveAdjustments;
using Platinum.Leave.Domain.LeaveDays;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Application.Workspace;

// Read models of the Leave workspace (dashboard, approvals inbox, team view, transaction detail). They are returned
// as JSON as they are; enums serialise as strings.

public sealed record PersonRef(int EmployeeId, string? EmpCode, string Name);

/// <summary>A position with who holds its authority today (an active acting employee replaces the incumbent).</summary>
public sealed record PositionHolding(int PositionId, string Description, string? HolderName, bool HolderIsActing, bool IsVacant, bool IsDisabled, int? HolderEmployeeId = null);

/// <summary>Visual tone of a status or timeline entry.</summary>
public enum ProgressTone
{
    Draft,
    Pending,
    Approved,
    Declined,
    Cancelled,
    Exception,
    Skipped,
    Automatic,
    Override,
    Info,
}

/// <summary>Where a transaction is in its approval, in words.</summary>
/// <param name="CurrentPositions">The positions holding the current level (with today's holders), when pending.</param>
public sealed record ApprovalProgress(
    string Stage,
    ProgressTone Tone,
    ApprovalInstanceStatus? RunStatus,
    ApprovalOutcome? Outcome,
    byte? CurrentLevelNo,
    byte LevelCount,
    string? CurrentLevelLabel,
    IReadOnlyList<PositionHolding> CurrentPositions);

/// <summary>Why a transaction is in the user's approval inbox.</summary>
public enum InboxRelation
{
    /// <summary>The user holds a position of the current level: they may approve or decline.</summary>
    Action,

    /// <summary>The user is the Leave Master Approver: override only.</summary>
    Override,

    /// <summary>Visible (team, HR or Leave Setup) but not the user's to action.</summary>
    ViewOnly,
}

/// <summary>
/// One transaction in a list (dashboard, inbox, team, my transactions). A bulk upload batch (type BulkUpload) has no
/// single employee: <see cref="Employee"/> then describes its size, and <see cref="LineCount"/> and
/// <see cref="FileName"/> are set. A transaction of a batch has <see cref="UploadBatchId"/> (its progress is the batch's).
/// </summary>
public sealed record TransactionListItem(
    ApprovalTransactionType TransactionType,
    int Id,
    string DocumentNumber,
    PersonRef Employee,
    string? Department,
    string? Division,
    string LeaveType,
    string? LeaveTypeColor,
    DateOnly? StartDate,
    DateOnly? EndDate,
    DateOnly? EffectiveDate,
    decimal Units,
    BalanceUnit Unit,
    LeaveRequestStatus Status,
    DateTime CreatedDate,
    DateTime? SubmittedDate,
    ApprovalProgress Progress,
    InboxRelation? Relation,
    int? InstanceId,
    int? InstanceVersion,
    int? UploadBatchId = null,
    int? LineCount = null,
    string? FileName = null);

/// <summary>A leave balance of the signed-in employee (from the existing balance reader).</summary>
public sealed record BalanceView(int LeaveTypeId, string LeaveType, BalanceUnit Unit, decimal Balance, decimal Pending, decimal Available);

/// <summary>What the user may do or open.</summary>
public sealed record WorkspaceCapabilities(
    bool IsEmployee,
    bool CanRequestLeave,
    bool CanCaptureLeave,
    bool CanAdjust,
    bool CanViewCalendar,
    bool IsLeaveSetup,
    bool IsMasterApprover,
    bool HoldsApprovalPosition,
    bool HasTeam);

public sealed record DashboardView(
    PersonRef? Me,
    string? MyPosition,
    bool ProcessingEnabled,
    WorkspaceCapabilities Capabilities,
    IReadOnlyList<BalanceView> Balances,
    IReadOnlyList<TransactionListItem> MyOpen,
    IReadOnlyList<TransactionListItem> MyRecent,
    int AwaitingMyActionCount,
    IReadOnlyList<TransactionListItem> AwaitingMyAction,
    int TeamSize,
    int TeamPendingCount,
    IReadOnlyList<TransactionListItem> TeamUpcoming,
    int? ExceptionCount);

/// <summary>An approval exception, with the transaction it concerns.</summary>
public sealed record InboxExceptionItem(TransactionListItem Transaction, string Kind, string Message, IReadOnlyList<int> PositionIds);

public sealed record InboxView(
    bool ProcessingEnabled,
    WorkspaceCapabilities Capabilities,
    IReadOnlyList<TransactionListItem> Items,
    IReadOnlyList<InboxExceptionItem>? Exceptions);

public sealed record TeamMember(PersonRef Employee, string? Position, string? Department, string? Division, bool OnLeaveToday);

public sealed record TeamView(IReadOnlyList<TeamMember> Members, IReadOnlyList<TransactionListItem> Requests);

// ---- transaction detail ------------------------------------------------------------------------------------------

public sealed record AccessView(TransactionAccessLevel Level, bool Own, bool Approver, bool ApprovalChain, bool Hr, bool MasterApprover, bool Manager, bool Setup);

public sealed record DayView(DateOnly Date, decimal Portion, decimal ChargedUnits, DayExclusion Exclusion, string? Shift, string? PublicHoliday, bool IsActive);

/// <param name="Reason">Full access only.</param>
/// <param name="Notes">Full access only.</param>
public sealed record RequestDetail(
    LeaveRequestSource Source,
    LeaveBaseType LeaveBaseType,
    DateOnly StartDate,
    DateOnly EndDate,
    bool FirstDayIsHalfDay,
    bool LastDayIsHalfDay,
    decimal TotalUnits,
    BalanceUnit Unit,
    string? Reason,
    string? Notes,
    string? ManualDocumentNumber,
    string? DecisionReason,
    string? CancellationReason,
    IReadOnlyList<DayView> Days);

/// <param name="Reason">Full access only.</param>
public sealed record AdjustmentDetail(
    LeaveAdjustmentType AdjustmentType,
    string Rule,
    decimal Units,
    BalanceUnit Unit,
    DateOnly EffectiveDate,
    string? Reason,
    string? ManualDocumentNumber,
    string? DecisionReason,
    string? CancellationReason);

public sealed record DocumentView(int Id, string FileName, string? Description, string ContentType, long SizeBytes, string? UploadedBy, DateTime UploadedDate);

/// <summary>One transaction of a bulk upload batch, as its approvers see it.</summary>
/// <param name="Description">Leave type (and deduction priority rule for adjustments).</param>
public sealed record BatchLineView(
    ApprovalTransactionType TransactionType,
    int Id,
    string DocumentNumber,
    PersonRef Employee,
    string Description,
    DateOnly? StartDate,
    DateOnly? EndDate,
    DateOnly? EffectiveDate,
    decimal Units,
    BalanceUnit Unit,
    LeaveRequestStatus Status);

/// <summary>A bulk upload batch in the Uploaded batches list.</summary>
/// <param name="CanCancel">The user uploaded it and no level has been approved yet.</param>
public sealed record BatchListItem(TransactionListItem Batch, Domain.BulkUploads.UploadBatchType UploadType, string? UploadedBy, bool UploadedByMe, bool CanCancel);

/// <summary>A bulk upload batch: the file and every transaction in it.</summary>
public sealed record BatchDetail(
    Domain.BulkUploads.UploadBatchType UploadType,
    string FileName,
    int LineCount,
    int EmployeeCount,
    string? Comment,
    string? UploadedBy,
    string? DecisionReason,
    string? CancellationReason,
    IReadOnlyList<BatchLineView> Lines);

public sealed record StepView(
    byte LevelNo,
    string Label,
    ApprovalStepRole Role,
    ApprovalStepStatus Status,
    ProgressTone Tone,
    RoutingExceptionCode? ExceptionCode,
    string? ExceptionMessage,
    IReadOnlyList<PositionHolding> Positions,
    PersonRef? ActionedBy,
    string? ActionedVia,
    bool ActionedAsActing,
    DateTime? ClosedDate,
    string? Comment);

/// <summary>One entry of the workflow timeline. <see cref="Actor"/> is null for system (automatic) events.</summary>
public sealed record TimelineEvent(
    long Id,
    ApprovalEventType EventType,
    ProgressTone Tone,
    string Title,
    byte? LevelNo,
    PersonRef? Actor,
    string? ActorUserName,
    string? Position,
    bool IsActing,
    bool IsMasterApprover,
    string? Detail,
    string? Comment,
    DateTime OccurredAt);

public sealed record RoundView(
    int InstanceId,
    int Version,
    short RoundNo,
    ApprovalMethod Method,
    byte? OrganogramLevels,
    string? WorkflowName,
    WorkflowMatch? WorkflowMatch,
    ApprovalInstanceStatus Status,
    ApprovalOutcome? Outcome,
    byte? CurrentLevelNo,
    DateTime SubmittedDate,
    string? SubmittedBy,
    DateTime? CompletedDate,
    IReadOnlyList<StepView> Steps,
    IReadOnlyList<TimelineEvent> Timeline);

/// <summary>
/// The actions the user is authorised to take now. While <paramref name="ProcessingEnabled"/> is false the page shows them
/// disabled with <paramref name="Notice"/>, and the API refuses them anyway.
/// </summary>
public sealed record ActionsView(
    bool ProcessingEnabled,
    int? InstanceId,
    int? Version,
    bool CanApprove,
    bool CanDecline,
    bool CanOverride,
    bool CanCancel,
    string? ActingThrough,
    string? Notice,
    bool CanCancelApproved = false);

/// <param name="Batch">A bulk upload batch. A transaction of a batch shows the batch's rounds (it is decided with it).</param>
public sealed record TransactionDetail(
    TransactionListItem Summary,
    AccessView Access,
    RequestDetail? Request,
    AdjustmentDetail? Adjustment,
    IReadOnlyList<BalanceView>? Balances,
    IReadOnlyList<DocumentView>? Documents,
    IReadOnlyList<RoundView> Rounds,
    ActionsView Actions,
    BatchDetail? Batch = null,
    SchemeChangeTransactionDetail? SchemeChange = null);

/// <summary>A scheme change on the transaction page: what it changes and its impact per Leave Type.</summary>
public sealed record SchemeChangeTransactionDetail(
    string? FromScheme,
    Domain.Employees.AssignmentType? FromAssignmentType,
    string? ToScheme,
    Domain.Employees.AssignmentType ToAssignmentType,
    DateOnly EffectiveDate,
    string? Reason,
    string? DecisionReason,
    string? CancellationReason,
    SchemeChanges.SchemeChangeImpact? Impact);
