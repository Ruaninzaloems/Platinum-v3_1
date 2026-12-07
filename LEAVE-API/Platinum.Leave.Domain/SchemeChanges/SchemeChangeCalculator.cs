using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Domain.SchemeChanges;

/// <summary>dbo.Leave_SchemeChangeType.TypeGroup (docs/database/25-leave-scheme-changes.sql); Continuing is never stored.</summary>
public enum SchemeChangeTypeGroup : byte
{
    /// <summary>In both the old and the new entitlement: nothing happens.</summary>
    Continuing = 1,

    /// <summary>The employee loses it: its balance is transferred, forfeited or encashed.</summary>
    Ending = 2,

    /// <summary>The employee gains it from the effective date.</summary>
    New = 3,
}

/// <summary>dbo.Leave_SchemeChangeType.BalanceAction: what happens to an ending type's balance (E3).</summary>
public enum SchemeChangeAction : byte
{
    Transfer = 1,
    Forfeit = 2,
    Encash = 3,
}

/// <summary>dbo.Leave_SchemeChangeLine.Outcome.</summary>
public enum SchemeChangeOutcome : byte
{
    /// <summary>Moved to the target type's first rule; a negative balance is transferred too (Q3).</summary>
    Transferred = 1,

    /// <summary>A positive balance with Forfeit.</summary>
    Forfeited = 2,

    /// <summary>A positive balance with Encash.</summary>
    Encashed = 3,

    /// <summary>A negative balance with Forfeit or Encash, brought back to zero (Q3).</summary>
    WrittenOff = 4,
}

/// <summary>
/// How one rule of an ending type is closed by a scheme change (employment-change design §4.3).
/// <see cref="PostedUnits"/> closes <see cref="Balance"/> on the old rule; a transfer adds <see cref="Balance"/> to the
/// target rule. <see cref="LaterUnits"/> are entries dated on or after the effective date that were not counted.
/// </summary>
public sealed record SchemeChangeClosing(
    int LeaveTypeId,
    int LeaveTypeRuleId,
    DateOnly EffectiveDate,
    SchemeChangeOutcome Outcome,
    decimal Balance,
    decimal LaterUnits,
    int? TargetLeaveTypeId,
    int? TargetLeaveTypeRuleId)
{
    public decimal PostedUnits => -Balance;

    /// <summary>The day the balance is taken at: the last day of the old entitlement (the ledger SourceDate).</summary>
    public DateOnly BalanceDate => EffectiveDate.AddDays(-1);

    public LedgerEntryType EntryType => Outcome switch
    {
        SchemeChangeOutcome.Transferred => LedgerEntryType.Transfer,
        SchemeChangeOutcome.Forfeited => LedgerEntryType.Forfeit,
        SchemeChangeOutcome.Encashed => LedgerEntryType.Encashed,
        _ => LedgerEntryType.Adjustment,
    };

    /// <summary>The ledger entries of the line: out of the old rule and, for a transfer, into the target rule.</summary>
    public IReadOnlyList<LedgerPosting> Postings(int employeeId, int lineId)
    {
        var postings = new List<LedgerPosting>
        {
            new(employeeId, LeaveTypeId, LeaveTypeRuleId, EntryType, EffectiveDate, PostedUnits, LedgerSourceKind.SchemeChange, lineId, BalanceDate),
        };
        if (Outcome == SchemeChangeOutcome.Transferred)
        {
            postings.Add(new(employeeId, TargetLeaveTypeId!.Value, TargetLeaveTypeRuleId!.Value, LedgerEntryType.Transfer, EffectiveDate, Balance,
                LedgerSourceKind.SchemeChange, lineId, BalanceDate));
        }

        return postings;
    }

    /// <summary>Same outcome and inputs, so nothing needs to be posted again.</summary>
    public bool SameAs(SchemeChangeClosing other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return this == other;
    }
}

/// <summary>A ledger entry of the ending type as the closing sees it.</summary>
public sealed record SchemeChangeLedgerEntry(int LeaveTypeRuleId, DateOnly EffectiveDate, decimal Units, LedgerSourceKind SourceKind);

/// <param name="Today">Lines are posted from the effective date.</param>
/// <param name="EffectiveDate">The first day of the new assignment.</param>
/// <param name="LeaveType">The ending type.</param>
/// <param name="Target">The type a Transfer moves the balance to; null for Forfeit and Encash.</param>
/// <param name="Entries">The ending type's ledger entries, except those posted by this change's own lines (they are recalculated, not read).</param>
public sealed record SchemeChangeClosingInput(
    DateOnly Today,
    DateOnly EffectiveDate,
    LeaveType LeaveType,
    SchemeChangeAction Action,
    LeaveType? Target,
    IReadOnlyList<SchemeChangeLedgerEntry> Entries);

/// <summary>
/// Closes the balance of a Leave Type an employee loses through a scheme change (employment-change design §4.3, agreed
/// decisions E3, Q2 and Q3). Pure: the caller loads the inputs and posts the differences, recalculating on every pass
/// like termination, because the ending type's last part-month accrual (E4) arrives only when its payroll period is
/// processed.
/// <list type="bullet">
/// <item>Nothing is closed before the effective date.</item>
/// <item>Each rule's balance is taken on the day before the effective date: entries dated before the effective date,
/// plus cycle-end entries dated on or before it (the cycle that ended the day before is closed normally). Cycle-end
/// entries dated later are the expiry of carried units, posted in advance: they are not counted, so the full balance
/// moves, and cycle-end processing reverses that expiry because the units have left the rule (Q2). Other later
/// entries are reported as <see cref="SchemeChangeClosing.LaterUnits"/>.</item>
/// <item>Transfer moves any non-zero balance to the target type's first rule (deduction priority). Forfeit and Encash
/// close a positive balance; a negative balance is written off (Q3). A zero balance gives no line.</item>
/// </list>
/// </summary>
public static class SchemeChangeCalculator
{
    public static IReadOnlyList<SchemeChangeClosing> Calculate(SchemeChangeClosingInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.EffectiveDate > input.Today)
        {
            return [];
        }

        var targetRule = input.Action == SchemeChangeAction.Transfer ? TargetRule(input.LeaveType, input.Target) : null;
        var effective = input.EffectiveDate;
        bool Counted(SchemeChangeLedgerEntry e) =>
            e.EffectiveDate < effective || (e.SourceKind == LedgerSourceKind.CycleEnd && e.EffectiveDate <= effective);
        bool Expiry(SchemeChangeLedgerEntry e) => e.SourceKind == LedgerSourceKind.CycleEnd && e.EffectiveDate > effective;

        var results = new List<SchemeChangeClosing>();
        foreach (var rule in input.Entries.GroupBy(e => e.LeaveTypeRuleId).OrderBy(g => g.Key))
        {
            var balance = Round(rule.Where(Counted).Sum(e => e.Units));
            var later = Round(rule.Where(e => !Counted(e) && !Expiry(e)).Sum(e => e.Units));
            if (balance == 0m)
            {
                continue;
            }

            var outcome = input.Action switch
            {
                SchemeChangeAction.Transfer => SchemeChangeOutcome.Transferred,
                _ when balance < 0m => SchemeChangeOutcome.WrittenOff,
                SchemeChangeAction.Encash => SchemeChangeOutcome.Encashed,
                _ => SchemeChangeOutcome.Forfeited,
            };
            results.Add(new SchemeChangeClosing(
                input.LeaveType.Id,
                rule.Key,
                effective,
                outcome,
                balance,
                later,
                targetRule is null ? null : input.Target!.Id,
                targetRule?.Id));
        }

        return results;
    }

    /// <summary>
    /// The default action for an ending type (E3): Transfer to the type of the new entitlement with the same Leave
    /// Classification and balance unit (the first by description when there are several), otherwise Forfeit.
    /// </summary>
    public static (SchemeChangeAction Action, LeaveType? Target) DefaultAction(LeaveType ending, IEnumerable<LeaveType> newEntitlement)
    {
        ArgumentNullException.ThrowIfNull(ending);
        ArgumentNullException.ThrowIfNull(newEntitlement);
        var target = newEntitlement
            .Where(t => t.Id != ending.Id && CanTransfer(ending, t) && t.LeaveClassificationId == ending.LeaveClassificationId)
            .OrderBy(t => t.Description, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Id)
            .FirstOrDefault();
        return target is null ? (SchemeChangeAction.Forfeit, null) : (SchemeChangeAction.Transfer, target);
    }

    /// <summary>A balance can only move between types with the same balance unit (no days-to-hours conversion), into a type with rules.</summary>
    public static bool CanTransfer(LeaveType from, LeaveType to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        return from.BalanceUnit == to.BalanceUnit && to.Rules.Count > 0;
    }

    /// <summary>The rule that receives a transfer: the target type's first deduction priority.</summary>
    public static LeaveTypeRule TargetRule(LeaveType from, LeaveType? target)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (target is null || !CanTransfer(from, target))
        {
            throw new InvalidOperationException($"{from.Description} cannot be transferred to {target?.Description ?? "no Leave Type"}.");
        }

        return target.Rules.OrderBy(r => r.DeductionPriority).First();
    }

    private static decimal Round(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);
}
