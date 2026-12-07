using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveRequests;

namespace Platinum.Leave.Domain.LeaveAdjustments;

// Codes are stored as tinyint; the values match the CHECK constraints in docs/database/09-leave-adjustments.sql.
// Status and change types use the same codes as leave requests (LeaveRequestStatus / LeaveRequestChangeType).

public enum LeaveAdjustmentType : byte
{
    /// <summary>The cut-over balance: a draft with its documents, then submitted for approval like any adjustment.</summary>
    OpeningBalance = 1,

    /// <summary>A correction up or down.</summary>
    Adjustment = 2,

    /// <summary>Days paid out instead of taken; always reduces the balance.</summary>
    Encashment = 3,
}

public enum LeaveAdjustmentSource : byte
{
    Page = 1,
    BulkUpload = 2,
}

/// <summary>
/// The values a capturer enters. <see cref="Units"/> is signed as it changes the balance: positive adds, negative
/// removes (an encashment is always negative; the page asks for the days to encash and sends them negated).
/// </summary>
public sealed record LeaveAdjustmentDetails(
    LeaveAdjustmentType? AdjustmentType,
    int? LeaveTypeId,
    int? LeaveTypeRuleId,
    decimal? Units,
    DateOnly? EffectiveDate,
    string? Reason,
    string? ManualDocumentNumber)
{
    public const int ReasonMaxLength = 500;
    public const int ManualDocumentNumberMaxLength = 40;

    public string? TrimmedReason => string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim();

    public string? TrimmedManualDocumentNumber => string.IsNullOrWhiteSpace(ManualDocumentNumber) ? null : ManualDocumentNumber.Trim();

    /// <summary>Checks the values on their own; entitlement, rules, balances and dates are checked against stored data.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (AdjustmentType is null || !Enum.IsDefined(AdjustmentType.Value))
        {
            errors.Add(new(nameof(AdjustmentType), "Adjustment Type is required."));
        }

        if (LeaveTypeId is null)
        {
            errors.Add(new(nameof(LeaveTypeId), "Leave Type is required."));
        }

        if (LeaveTypeRuleId is null)
        {
            errors.Add(new(nameof(LeaveTypeRuleId), "Deduction Priority is required."));
        }

        if (Units is not decimal units || units == 0m)
        {
            errors.Add(new(nameof(Units), "Enter the number of days or hours (not zero)."));
        }
        else if (decimal.Round(units, 4) != units)
        {
            errors.Add(new(nameof(Units), "Use at most 4 decimal places."));
        }
        else if (AdjustmentType == LeaveAdjustmentType.Encashment && units > 0m)
        {
            errors.Add(new(nameof(Units), "An encashment reduces the balance."));
        }

        if (EffectiveDate is null)
        {
            errors.Add(new(nameof(EffectiveDate), "Effective Date is required."));
        }

        if (TrimmedReason is null)
        {
            errors.Add(new(nameof(Reason), "Reason for Adjustment is required."));
        }
        else if (TrimmedReason.Length > ReasonMaxLength)
        {
            errors.Add(new(nameof(Reason), $"Reason for Adjustment cannot be longer than {ReasonMaxLength} characters."));
        }

        if (TrimmedManualDocumentNumber is { Length: > ManualDocumentNumberMaxLength })
        {
            errors.Add(new(nameof(ManualDocumentNumber), $"Manual Document Number cannot be longer than {ManualDocumentNumberMaxLength} characters."));
        }

        return errors;
    }
}

/// <summary>
/// A leave adjustment document (dbo.Leave_Adjustment), shown as LA-{Id}. It changes the balance only once approved,
/// when it is posted to the ledger. ModifiedDate is the concurrency token.
/// </summary>
public sealed class LeaveAdjustment
{
    private LeaveAdjustment()
    {
    }

    public int Id { get; private set; }

    public int EmployeeId { get; private set; }

    public int LeaveTypeId { get; private set; }

    public int LeaveTypeRuleId { get; private set; }

    public LeaveAdjustmentType AdjustmentType { get; private set; }

    public decimal Units { get; private set; }

    public BalanceUnit BalanceUnit { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string? ManualDocumentNumber { get; private set; }

    public LeaveAdjustmentSource Source { get; private set; }

    /// <summary>
    /// The bulk upload batch this adjustment was submitted in (dbo.Leave_UploadBatch, script 17). Such an adjustment has
    /// no approval run of its own: it is approved, declined or cancelled with its batch, never on its own.
    /// </summary>
    public int? UploadBatchId { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    public int? SubmittedBy { get; private set; }

    public DateTime? SubmittedDate { get; private set; }

    public int? DecisionBy { get; private set; }

    public DateTime? DecisionDate { get; private set; }

    public string? DecisionReason { get; private set; }

    public int? CancelledBy { get; private set; }

    public DateTime? CancelledDate { get; private set; }

    public string? CancellationReason { get; private set; }

    public int CreatedBy { get; private set; }

    public DateTime CreatedDate { get; private set; }

    public int? ModifiedBy { get; private set; }

    public DateTime? ModifiedDate { get; private set; }

    public long Version => AuditStamp.Version(CreatedDate, ModifiedDate);

    public bool IsDraft => Status == LeaveRequestStatus.Draft;

    public string DocumentNumber => $"LA-{Id}";

    public LeaveAdjustmentDetails Details =>
        new(AdjustmentType, LeaveTypeId, LeaveTypeRuleId, Units, EffectiveDate, Reason, ManualDocumentNumber);

    /// <summary>A new draft from validated details.</summary>
    public static LeaveAdjustment CreateDraft(int employeeId, LeaveAdjustmentSource source, LeaveAdjustmentDetails details, BalanceUnit unit, int userId, DateTime now)
    {
        var adjustment = new LeaveAdjustment
        {
            EmployeeId = employeeId,
            Source = source,
            Status = LeaveRequestStatus.Draft,
            CreatedBy = userId,
            CreatedDate = now,
        };
        adjustment.Apply(details, unit);
        return adjustment;
    }

    /// <summary>A submitted copy of this draft (the approval engine routes it in the same transaction).</summary>
    public LeaveAdjustment Submitted(int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be submitted.");
        }

        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Submitted;
        copy.SubmittedBy = userId;
        copy.SubmittedDate = copy.ModifiedDate;
        return copy;
    }

    /// <summary>A submitted copy of this bulk-uploaded draft, as part of batch <paramref name="uploadBatchId"/>.</summary>
    public LeaveAdjustment SubmittedInBatch(int uploadBatchId, int userId, DateTime now)
    {
        if (Source != LeaveAdjustmentSource.BulkUpload)
        {
            throw new InvalidOperationException("Only a bulk-uploaded adjustment can be part of a batch.");
        }

        var copy = Submitted(userId, now);
        copy.UploadBatchId = uploadBatchId;
        return copy;
    }

    /// <summary>
    /// The approved copy of this submitted adjustment, when its approval run finished. <paramref name="decisionBy"/> is
    /// the approver whose action completed it, or null when it was approved automatically.
    /// </summary>
    public LeaveAdjustment ApprovedByWorkflow(int? decisionBy, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Approved;
        copy.DecisionBy = decisionBy;
        copy.DecisionDate = copy.ModifiedDate;
        return copy;
    }

    public LeaveAdjustment DeclinedByWorkflow(string reason, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Declined;
        copy.DecisionBy = userId;
        copy.DecisionDate = copy.ModifiedDate;
        copy.DecisionReason = reason.Trim();
        return copy;
    }

    private void RequireSubmitted()
    {
        if (Status != LeaveRequestStatus.Submitted)
        {
            throw new InvalidOperationException("Only a submitted adjustment can be decided by its approval workflow.");
        }
    }

    /// <summary>A copy of this submitted adjustment with new values, before its first approval (the caller resubmits it).</summary>
    public LeaveAdjustment WithPendingChanges(LeaveAdjustmentDetails details, BalanceUnit unit, int userId, DateTime now)
    {
        RequireSubmitted();
        var copy = Copy(userId, now);
        copy.Apply(details, unit);
        return copy;
    }

    public LeaveAdjustment WithDraftChanges(LeaveAdjustmentDetails details, BalanceUnit unit, int userId, DateTime now)
    {
        if (!IsDraft)
        {
            throw new InvalidOperationException("Only a draft can be edited.");
        }

        var copy = Copy(userId, now);
        copy.Apply(details, unit);
        return copy;
    }

    /// <summary>
    /// A cancelled copy of a draft or a pending (submitted) adjustment. Approved adjustments, encashments and opening
    /// balances are never cancelled (agreed 2026-10-29): a mistake is corrected with a new adjustment.
    /// </summary>
    public LeaveAdjustment Cancelled(string reason, int userId, DateTime now)
    {
        if (Status is not (LeaveRequestStatus.Draft or LeaveRequestStatus.Submitted))
        {
            throw new InvalidOperationException("Only a draft or pending adjustment can be cancelled; an approved one is corrected with a new adjustment.");
        }

        var copy = Copy(userId, now);
        copy.Status = LeaveRequestStatus.Cancelled;
        copy.CancelledBy = userId;
        copy.CancelledDate = copy.ModifiedDate;
        copy.CancellationReason = reason.Trim();
        return copy;
    }

    private void Apply(LeaveAdjustmentDetails details, BalanceUnit unit)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (details.AdjustmentType is null || details.LeaveTypeId is null || details.LeaveTypeRuleId is null
            || details.Units is null || details.EffectiveDate is null || details.TrimmedReason is null)
        {
            throw new ArgumentException("Validate the details first.", nameof(details));
        }

        AdjustmentType = details.AdjustmentType.Value;
        LeaveTypeId = details.LeaveTypeId.Value;
        LeaveTypeRuleId = details.LeaveTypeRuleId.Value;
        Units = details.Units.Value;
        BalanceUnit = unit;
        EffectiveDate = details.EffectiveDate.Value;
        Reason = details.TrimmedReason;
        ManualDocumentNumber = details.TrimmedManualDocumentNumber;
    }

    private LeaveAdjustment Copy(int userId, DateTime now) => new()
    {
        Id = Id,
        EmployeeId = EmployeeId,
        LeaveTypeId = LeaveTypeId,
        LeaveTypeRuleId = LeaveTypeRuleId,
        AdjustmentType = AdjustmentType,
        Units = Units,
        BalanceUnit = BalanceUnit,
        EffectiveDate = EffectiveDate,
        Reason = Reason,
        ManualDocumentNumber = ManualDocumentNumber,
        Source = Source,
        UploadBatchId = UploadBatchId,
        Status = Status,
        SubmittedBy = SubmittedBy,
        SubmittedDate = SubmittedDate,
        DecisionBy = DecisionBy,
        DecisionDate = DecisionDate,
        DecisionReason = DecisionReason,
        CancelledBy = CancelledBy,
        CancelledDate = CancelledDate,
        CancellationReason = CancellationReason,
        CreatedBy = CreatedBy,
        CreatedDate = CreatedDate,
        ModifiedBy = userId,
        ModifiedDate = AuditStamp.Next(now, ModifiedDate ?? CreatedDate),
    };
}

/// <summary>A snapshot of an adjustment after one change (dbo.Leave_AdjustmentHistory, insert-only).</summary>
public sealed class LeaveAdjustmentHistory
{
    private LeaveAdjustmentHistory()
    {
    }

    public long Id { get; private set; }

    public int LeaveAdjustmentId { get; private set; }

    public int EmployeeId { get; private set; }

    public LeaveRequestChangeType ChangeType { get; private set; }

    public LeaveRequestStatus Status { get; private set; }

    public LeaveAdjustmentType AdjustmentType { get; private set; }

    public int LeaveTypeId { get; private set; }

    public int LeaveTypeRuleId { get; private set; }

    public decimal Units { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string? ManualDocumentNumber { get; private set; }

    public string? Comment { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static LeaveAdjustmentHistory Capture(LeaveAdjustment adjustment, LeaveRequestChangeType changeType, string? comment, int userId, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(adjustment);
        return new LeaveAdjustmentHistory
        {
            LeaveAdjustmentId = adjustment.Id,
            EmployeeId = adjustment.EmployeeId,
            ChangeType = changeType,
            Status = adjustment.Status,
            AdjustmentType = adjustment.AdjustmentType,
            LeaveTypeId = adjustment.LeaveTypeId,
            LeaveTypeRuleId = adjustment.LeaveTypeRuleId,
            Units = adjustment.Units,
            EffectiveDate = adjustment.EffectiveDate,
            Reason = adjustment.Reason,
            ManualDocumentNumber = adjustment.ManualDocumentNumber,
            Comment = comment,
            ChangedBy = userId,
            ChangedDate = now,
        };
    }
}
