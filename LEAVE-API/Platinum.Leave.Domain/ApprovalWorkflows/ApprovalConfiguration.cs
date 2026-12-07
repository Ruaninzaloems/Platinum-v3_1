namespace Platinum.Leave.Domain.ApprovalWorkflows;

/// <summary>
/// The seven independently configured approval transaction types (stored as tinyint; docs/database scripts 13, 17 and 25).
/// Mapping: Leave_Request.Source 1 (HR) and 3 (Bulk upload drafts from before batches) → CaptureLeave; Source 2 →
/// SelfService; Leave_Adjustment.AdjustmentType 2 → Adjustment, 3 → Encashment, 1 → OpeningBalance; a bulk upload
/// batch (Leave_UploadBatch) → BulkUpload; a scheme change (Leave_SchemeChange) → SchemeChange.
/// </summary>
public enum ApprovalTransactionType : byte
{
    CaptureLeave = 1,
    SelfService = 2,
    Adjustment = 3,
    Encashment = 4,
    OpeningBalance = 5,

    /// <summary>A whole bulk upload file, approved as one (always the Configured method, default workflow only).</summary>
    BulkUpload = 6,

    /// <summary>An employee's move to another Leave Scheme or to Not Entitled (SC-{Id}); both methods are allowed.</summary>
    SchemeChange = 7,
}

public enum ApprovalMethod : byte
{
    /// <summary>Named workflows of up to four levels of positions, chosen by division, department or default.</summary>
    Configured = 1,

    /// <summary>The position hierarchy: Leave Recommender (1 level), then Leave Approver (2 levels).</summary>
    Organogram = 2,
}

public static class ApprovalTransactionTypes
{
    public static IReadOnlyList<ApprovalTransactionType> All { get; } =
    [
        ApprovalTransactionType.CaptureLeave,
        ApprovalTransactionType.SelfService,
        ApprovalTransactionType.Adjustment,
        ApprovalTransactionType.Encashment,
        ApprovalTransactionType.OpeningBalance,
        ApprovalTransactionType.BulkUpload,
        ApprovalTransactionType.SchemeChange,
    ];

    public static string Label(ApprovalTransactionType type) => type switch
    {
        ApprovalTransactionType.CaptureLeave => "Capture Leave (HR)",
        ApprovalTransactionType.SelfService => "Request Leave (Self-Service)",
        ApprovalTransactionType.Adjustment => "Leave Adjustments",
        ApprovalTransactionType.Encashment => "Leave Encashments",
        ApprovalTransactionType.OpeningBalance => "Leave Opening Balances",
        ApprovalTransactionType.BulkUpload => "Bulk Uploads",
        ApprovalTransactionType.SchemeChange => "Leave Scheme Changes",
        _ => type.ToString(),
    };

    /// <summary>Bulk uploads have no single employee: Configured method and the default workflow only.</summary>
    public static bool IsBatch(ApprovalTransactionType type) => type == ApprovalTransactionType.BulkUpload;

    public static bool IsDefined(ApprovalTransactionType type) => Enum.IsDefined(type);
}

/// <summary>dbo.Leave_ApprovalSetup: the approval method of one transaction type. No row = not configured.</summary>
public sealed class ApprovalSetup
{
    public const int MaxOrganogramLevels = 2;

    private ApprovalSetup()
    {
    }

    public ApprovalTransactionType TransactionType { get; private set; }

    public ApprovalMethod Method { get; private set; }

    /// <summary>1 or 2 for the organogram method; null for the configured method.</summary>
    public byte? OrganogramLevels { get; private set; }

    /// <summary>Optimistic concurrency token: 1 when created, +1 on every change.</summary>
    public int Version { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public static ApprovalSetup Create(ApprovalTransactionType type, ApprovalMethod method, byte? organogramLevels, int createdBy, DateTime utcNow) => new()
    {
        TransactionType = type,
        Method = method,
        OrganogramLevels = method == ApprovalMethod.Organogram ? organogramLevels : null,
        Version = 1,
        CreatedBy = createdBy,
        CreatedDate = utcNow,
    };

    public bool HasSettings(ApprovalMethod method, byte? organogramLevels) =>
        Method == method && OrganogramLevels == (method == ApprovalMethod.Organogram ? organogramLevels : null);

    public ApprovalSetup WithSettings(ApprovalMethod method, byte? organogramLevels, int modifiedBy, DateTime utcNow) => new()
    {
        TransactionType = TransactionType,
        Method = method,
        OrganogramLevels = method == ApprovalMethod.Organogram ? organogramLevels : null,
        Version = Version + 1,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = modifiedBy,
        ModifiedDate = utcNow,
    };
}

/// <summary>
/// dbo.Leave_ApprovalWorkflow: a named Configured Approval Workflow of one transaction type and one scope
/// (default, a department, or a division). Its levels are <see cref="ApprovalWorkflowPosition"/> rows. Workflows are
/// deactivated, never deleted; at most one is active per transaction type and scope.
/// </summary>
public sealed class ApprovalWorkflow
{
    public const int NameMaxLength = 100;
    public const int MaxLevels = 4;

    private ApprovalWorkflow()
    {
    }

    public int Id { get; private set; }

    public ApprovalTransactionType TransactionType { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>Const_Department.Department_ID; null = default scope.</summary>
    public int? DepartmentId { get; private set; }

    /// <summary>Const_Division.Division_ID; set only for a division scope (with its department).</summary>
    public int? DivisionId { get; private set; }

    public bool IsActive { get; private set; }

    public int Version { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public WorkflowScope Scope => new(DepartmentId, DivisionId);

    public static ApprovalWorkflow Create(ApprovalTransactionType type, string name, WorkflowScope scope, int createdBy, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new ApprovalWorkflow
        {
            TransactionType = type,
            Name = name.Trim(),
            DepartmentId = scope.DepartmentId,
            DivisionId = scope.DivisionId,
            IsActive = false,
            Version = 1,
            CreatedBy = createdBy,
            CreatedDate = utcNow,
        };
    }

    /// <summary>A copy with the new values, the next version and the modified audit.</summary>
    /// <param name="transactionType">A new transaction type (only for an inactive workflow that never routed an approval).</param>
    public ApprovalWorkflow With(string name, WorkflowScope scope, bool isActive, int modifiedBy, DateTime utcNow, ApprovalTransactionType? transactionType = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return new ApprovalWorkflow
        {
            Id = Id,
            TransactionType = transactionType ?? TransactionType,
            Name = name.Trim(),
            DepartmentId = scope.DepartmentId,
            DivisionId = scope.DivisionId,
            IsActive = isActive,
            Version = Version + 1,
            CreatedBy = CreatedBy,
            CreatedDate = CreatedDate,
            ModifiedBy = modifiedBy,
            ModifiedDate = utcNow,
        };
    }
}

/// <summary>dbo.Leave_ApprovalWorkflowPosition: one authorised position of one level of a workflow.</summary>
public sealed class ApprovalWorkflowPosition
{
    private ApprovalWorkflowPosition()
    {
    }

    public ApprovalWorkflowPosition(int workflowId, byte levelNo, int positionId)
    {
        WorkflowId = workflowId;
        LevelNo = levelNo;
        PositionId = positionId;
    }

    public int WorkflowId { get; private set; }

    public byte LevelNo { get; private set; }

    public int PositionId { get; private set; }
}

/// <summary>dbo.Leave_ApprovalConfigHistory: one changed field of one save, with the previous and new value as shown to users.</summary>
public sealed class ApprovalConfigHistory
{
    public const int FieldMaxLength = 50;
    public const int ValueMaxLength = 1000;

    private ApprovalConfigHistory()
    {
    }

    public long Id { get; private set; }

    public Guid ChangeSetId { get; private set; }

    public ApprovalTransactionType TransactionType { get; private set; }

    /// <summary>Null for a change of the transaction type's method.</summary>
    public int? WorkflowId { get; private set; }

    public string Field { get; private set; } = string.Empty;

    public string? PreviousValue { get; private set; }

    public string? NewValue { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static ApprovalConfigHistory Record(
        Guid changeSetId,
        ApprovalTransactionType type,
        int? workflowId,
        string field,
        string? previousValue,
        string? newValue,
        int changedBy,
        DateTime utcNow) => new()
        {
            ChangeSetId = changeSetId,
            TransactionType = type,
            WorkflowId = workflowId,
            Field = Fit(field, FieldMaxLength)!,
            PreviousValue = Fit(previousValue, ValueMaxLength),
            NewValue = Fit(newValue, ValueMaxLength),
            ChangedBy = changedBy,
            ChangedDate = utcNow,
        };

    private static string? Fit(string? text, int length) => text is null || text.Length <= length ? text : text[..(length - 1)] + "…";
}

/// <summary>Where a workflow applies: default (no department), a department, or a division of that department.</summary>
public sealed record WorkflowScope(int? DepartmentId, int? DivisionId)
{
    public static WorkflowScope Default { get; } = new(null, null);

    public bool IsDefault => DepartmentId is null && DivisionId is null;

    public bool IsDivision => DivisionId is not null;
}
