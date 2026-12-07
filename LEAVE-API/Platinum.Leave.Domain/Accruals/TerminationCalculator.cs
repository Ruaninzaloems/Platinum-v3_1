using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Domain.Accruals;

/// <summary>dbo.Leave_TerminationLine.Outcome (docs/database/22-leave-terminations.sql).</summary>
public enum TerminationOutcome : byte
{
    /// <summary>A positive balance of a Leave Type with Encash on Termination.</summary>
    Encashed = 1,

    /// <summary>A positive balance of any other Leave Type.</summary>
    Forfeited = 2,

    /// <summary>A negative balance (leave taken in advance), brought back to zero.</summary>
    WrittenOff = 3,
}

/// <summary>
/// How one rule's balance was closed at termination (accrual design §6e). <see cref="PostedUnits"/> closes
/// <see cref="Balance"/>; <see cref="LaterUnits"/> are entries dated after the termination date that were not counted.
/// </summary>
public sealed record TerminationResult(
    int LeaveTypeId,
    int LeaveTypeRuleId,
    DateOnly TerminationDate,
    TerminationOutcome Outcome,
    decimal Balance,
    decimal LaterUnits,
    bool EncashOnTermination)
{
    public decimal PostedUnits => -Balance;

    /// <summary>The ledger date: the day after the last day employed.</summary>
    public DateOnly EntryDate => TerminationDate.AddDays(1);

    public LedgerEntryType EntryType => Outcome switch
    {
        TerminationOutcome.Encashed => LedgerEntryType.Encashed,
        TerminationOutcome.Forfeited => LedgerEntryType.Forfeit,
        _ => LedgerEntryType.Adjustment,
    };

    /// <summary>Same outcome and inputs, so nothing needs to be posted again.</summary>
    public bool SameAs(TerminationResult other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return this == other;
    }
}

/// <summary>A ledger entry as termination processing sees it.</summary>
public sealed record TerminationLedgerEntry(int LeaveTypeRuleId, DateOnly EffectiveDate, decimal Units, LedgerSourceKind SourceKind);

/// <param name="EndDate">The EMS end date; null or 31/12/9999 when the employee is not terminated.</param>
public sealed record TerminationInput(DateOnly Today, DateOnly LeaveStartDate, DateOnly? EndDate, LeaveType LeaveType, IReadOnlyList<TerminationLedgerEntry> Entries);

/// <summary>
/// Closes a terminated employee's balances (accrual design §6e, decisions of 2026-11-06). Pure: the caller loads the
/// inputs and posts the results.
/// <list type="bullet">
/// <item>Terminated: an EMS end date before 31/12/9999, on or after the Leave Start Date, and before today (the pass
/// runs the day after the last day employed).</item>
/// <item>Each rule's balance counts the entries dated on or before the end date, plus every cycle-end entry (carried
/// units' expiry is posted in advance). Earlier termination entries are recalculated, not read. Other entries dated
/// later are reported as <see cref="TerminationResult.LaterUnits"/>.</item>
/// <item>A positive balance is encashed when the Leave Type has Encash on Termination, otherwise forfeited; a negative
/// balance is written off. A zero balance gives no result.</item>
/// </list>
/// </summary>
public static class TerminationCalculator
{
    /// <summary>The EMS end date of an employee who has not left.</summary>
    public static readonly DateOnly NoEndDate = new(9999, 12, 31);

    /// <summary>The termination date, when the employee is terminated for leave purposes on <paramref name="today"/>.</summary>
    public static DateOnly? TerminationDate(DateOnly? endDate, DateOnly leaveStartDate, DateOnly today) =>
        endDate is DateOnly end && end < NoEndDate && end >= leaveStartDate && end < today ? end : null;

    public static IReadOnlyList<TerminationResult> Calculate(TerminationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (TerminationDate(input.EndDate, input.LeaveStartDate, input.Today) is not DateOnly end)
        {
            return [];
        }

        var type = input.LeaveType;
        var results = new List<TerminationResult>();
        foreach (var rule in input.Entries.Where(e => e.SourceKind != LedgerSourceKind.Termination).GroupBy(e => e.LeaveTypeRuleId).OrderBy(g => g.Key))
        {
            bool Counted(TerminationLedgerEntry e) => e.EffectiveDate <= end || e.SourceKind == LedgerSourceKind.CycleEnd;
            var balance = Math.Round(rule.Where(Counted).Sum(e => e.Units), 4, MidpointRounding.AwayFromZero);
            var later = Math.Round(rule.Where(e => !Counted(e)).Sum(e => e.Units), 4, MidpointRounding.AwayFromZero);
            if (balance == 0m)
            {
                continue;
            }

            var outcome = balance < 0m ? TerminationOutcome.WrittenOff
                : type.EncashOnTermination ? TerminationOutcome.Encashed
                : TerminationOutcome.Forfeited;
            results.Add(new TerminationResult(type.Id, rule.Key, end, outcome, balance, later, type.EncashOnTermination));
        }

        return results;
    }
}
