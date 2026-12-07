namespace Platinum.Leave.Domain.Ledger;

// dbo.Leave_Ledger codes (docs/database/05-leave-requests-and-ledger.sql).

public enum LedgerEntryType : byte
{
    Opening = 1,
    Accrual = 2,
    Taken = 3,
    Adjustment = 4,
    CarryForward = 5,
    Forfeit = 6,
    Encashed = 7,

    /// <summary>A scheme change moved a balance between Leave Types (docs/database/25-leave-scheme-changes.sql).</summary>
    Transfer = 8,
}

public enum LedgerSourceKind : byte
{
    LeaveRequest = 1,
    LeaveAdjustment = 2,
    AccrualRun = 3,
    CycleEnd = 4,
    Encashment = 5,

    /// <summary>dbo.Leave_TerminationLine (docs/database/22-leave-terminations.sql).</summary>
    Termination = 6,

    /// <summary>dbo.Leave_SchemeChangeLine (docs/database/25-leave-scheme-changes.sql).</summary>
    SchemeChange = 7,
}

/// <summary>One balance movement to append to dbo.Leave_Ledger (current-cycle bucket).</summary>
/// <param name="CycleStartDate">The leave cycle the units belong to, when known (accruals record it).</param>
public sealed record LedgerPosting(
    int EmployeeId,
    int LeaveTypeId,
    int LeaveTypeRuleId,
    LedgerEntryType EntryType,
    DateOnly EffectiveDate,
    decimal Units,
    LedgerSourceKind SourceKind,
    int SourceId,
    DateOnly? SourceDate = null,
    DateOnly? CycleStartDate = null);
