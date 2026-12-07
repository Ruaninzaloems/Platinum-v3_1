namespace Platinum.Leave.Domain.ApprovalRouting;

// Codes of docs/database/14-leave-approval-engine.sql (stored as tinyint).

/// <summary>dbo.Leave_ApprovalInstance.Status.</summary>
public enum ApprovalInstanceStatus : byte
{
    Pending = 1,
    Approved = 2,
    Declined = 3,
    Cancelled = 4,

    /// <summary>Edited and resubmitted before its first approval: replaced by the next round.</summary>
    Superseded = 5,
}

/// <summary>dbo.Leave_ApprovalInstance.Outcome (finished runs only).</summary>
public enum ApprovalOutcome : byte
{
    /// <summary>At least one level was approved by an independent person.</summary>
    Approved = 1,

    /// <summary>Every level was skipped because the requester was its only eligible approver: no human approval.</summary>
    ApprovedAutomatically = 2,

    ApprovedByMasterApprover = 3,
    Declined = 4,
    DeclinedByMasterApprover = 5,
}

/// <summary>dbo.Leave_ApprovalInstance.WorkflowMatch: how a Configured Approval Workflow was chosen.</summary>
public enum WorkflowMatch : byte
{
    Division = 1,
    Department = 2,
    Default = 3,
}

/// <summary>dbo.Leave_ApprovalStep.RequiredRole.</summary>
public enum ApprovalStepRole : byte
{
    /// <summary>Any position of the workflow level.</summary>
    WorkflowLevel = 1,
    LeaveRecommender = 2,
    LeaveApprover = 3,
}

/// <summary>dbo.Leave_ApprovalStep.Status.</summary>
public enum ApprovalStepStatus : byte
{
    /// <summary>A later level, not yet actionable.</summary>
    Waiting = 1,

    /// <summary>The current level: any one eligible holder of its positions may approve or decline it.</summary>
    Pending = 2,

    /// <summary>A routing exception: not routed, or (when it became current) no eligible holder. Retried automatically.</summary>
    Unresolved = 3,

    Approved = 4,
    Declined = 5,

    /// <summary>Automatic: the requester was the only eligible approver.</summary>
    SkippedRequester = 6,

    SkippedByOverride = 7,

    /// <summary>Closed without action: the run was declined, cancelled or superseded first.</summary>
    Withdrawn = 8,
}

/// <summary>dbo.Leave_ApprovalStep.ExceptionCode (Unresolved steps only).</summary>
public enum RoutingExceptionCode : byte
{
    EmployeeHasNoPosition = 1,
    NoEligiblePositionAbove = 2,
    ReportingCycle = 3,
    MultipleSuperiors = 4,
    UnreadableConfiguration = 5,
    WaitingForPreviousLevel = 6,

    /// <summary>The level's positions are routed, but none had an eligible holder when it became current.</summary>
    NoEligibleHolder = 7,
}

/// <summary>dbo.Leave_ApprovalEvent.EventType.</summary>
public enum ApprovalEventType : byte
{
    Submitted = 1,
    Superseded = 2,
    PositionsAssigned = 3,
    RoutingException = 4,
    RetryStillUnresolved = 5,
    LevelActivated = 6,
    LevelApproved = 7,
    Declined = 8,
    SkippedRequester = 9,
    MasterApproverApproved = 10,
    MasterApproverDeclined = 11,
    SkippedByOverride = 12,
    TransactionApproved = 13,
    Cancelled = 14,
    TransactionApprovedAutomatically = 15,
}
