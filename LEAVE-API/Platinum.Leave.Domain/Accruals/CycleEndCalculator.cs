using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Ledger;

namespace Platinum.Leave.Domain.Accruals;

/// <summary>A rule's carry-forward settings, as used to close a cycle (a snapshot: later rule edits do not change it).</summary>
public sealed record CycleEndSettings(bool AllowCarryForward, decimal? MaxCarryForward, int? CarryForwardExpiryDays, decimal? CarryForwardBalanceThreshold)
{
    public static CycleEndSettings Of(LeaveTypeRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new(rule.AllowCarryForward, rule.MaxCarryForward, rule.CarryForwardExpiryDays, rule.CarryForwardBalanceThreshold);
    }
}

/// <summary>
/// How one cycle of one rule was closed (accrual design §5, B7). All units are in the Leave Type's balance unit.
/// </summary>
/// <param name="Remaining">The rule's balance at the end of <paramref name="CycleEndDate"/>.</param>
/// <param name="Carried">What carried forward into the next cycle; the rest of a positive remaining balance is forfeited.</param>
/// <param name="ExpiryDate">The last day the carried units can be used; null when they do not expire.</param>
/// <param name="UsedFromCarried">Leave dated from the new cycle start to the expiry date, up to the carried units (carried units are used first).</param>
/// <param name="Forfeited">Forfeited the day after the cycle end.</param>
/// <param name="Expired">Carried units left unused, forfeited the day after the expiry date.</param>
public sealed record CycleEndResult(
    int LeaveTypeId,
    int LeaveTypeRuleId,
    DateOnly CycleStartDate,
    DateOnly CycleEndDate,
    CycleEndSettings Settings,
    decimal Remaining,
    decimal Carried,
    DateOnly? ExpiryDate,
    decimal UsedFromCarried,
    decimal Forfeited,
    decimal Expired)
{
    /// <summary>The date of the Forfeit entry: the first day of the next cycle.</summary>
    public DateOnly ForfeitDate => CycleEndDate.AddDays(1);

    /// <summary>The date of the expiry Forfeit entry: the day after the expiry date.</summary>
    public DateOnly? ExpiryForfeitDate => ExpiryDate?.AddDays(1);

    /// <summary>True when nothing was carried, forfeited or expired.</summary>
    public bool IsEmpty => Carried == 0m && Forfeited == 0m && Expired == 0m;

    /// <summary>Same outcome and inputs, so nothing needs to be posted again.</summary>
    public bool SameAs(CycleEndResult other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return LeaveTypeRuleId == other.LeaveTypeRuleId && CycleStartDate == other.CycleStartDate && CycleEndDate == other.CycleEndDate
            && Settings == other.Settings && Remaining == other.Remaining && Carried == other.Carried && ExpiryDate == other.ExpiryDate
            && UsedFromCarried == other.UsedFromCarried && Forfeited == other.Forfeited && Expired == other.Expired;
    }
}

/// <summary>A ledger entry as cycle-end processing sees it.</summary>
/// <param name="IsCycleEnd">Posted by cycle-end processing (SourceKind 4); such entries are recalculated, not read.</param>
/// <param name="IsSchemeChangeOut">
/// A scheme change took the units out of this rule (SourceKind 7: a transfer out, forfeit, encashment or write-off, or
/// the reversal of one). They use carried units like leave taken, so the expiry posted in advance is reversed (agreed Q2).
/// </param>
public sealed record CycleEndLedgerEntry(int LeaveTypeRuleId, LedgerEntryType EntryType, DateOnly EffectiveDate, decimal Units, bool IsCycleEnd, bool IsSchemeChangeOut = false)
{
    /// <summary>
    /// Whether a ledger entry is a scheme change's movement out of its rule. A transfer has an entry out of the old rule
    /// (negative) and one into the target rule (positive); a reversal has the opposite sign of the entry it reverses.
    /// Every other scheme-change entry (forfeit, encashment, write-off) is on the old rule.
    /// </summary>
    public static bool SchemeChangeOut(LedgerSourceKind sourceKind, LedgerEntryType entryType, decimal units, bool isReversal) =>
        sourceKind == LedgerSourceKind.SchemeChange
        && (entryType != LedgerEntryType.Transfer || (units < 0m) != isReversal);
}

/// <param name="Today">Cycles ending before today are closed.</param>
/// <param name="LeaveStartDate">The V2 start: cycles ending before it were closed in the legacy system (the opening balance is after them).</param>
/// <param name="OpenFrom">The earliest date still open for leave processing (prior financial year lock); a stored result whose forfeit is dated before it is kept as it is.</param>
/// <param name="Stored">The current stored results for the employee and Leave Type.</param>
public sealed record CycleEndInput(
    DateOnly Today,
    DateOnly LeaveStartDate,
    DateOnly? OpenFrom,
    DateOnly? JoiningDate,
    DateOnly? EmploymentEndDate,
    LeaveType LeaveType,
    IReadOnlyList<CycleEndLedgerEntry> Ledger,
    IReadOnlyList<CycleEndResult> Stored,
    IReadOnlyList<DateOnly>? CycleStartDates = null);

/// <summary>
/// Closes an employee's leave cycles for one Leave Type (accrual design §5 and B7). Pure: the caller compares the
/// results with what is stored and posts the differences.
/// <list type="bullet">
/// <item>Each cycle that ended on or after the Leave Start Date and before today is closed for every rule that forfeits
/// unused leave (Forfeit Unused Leave Yes). Without forfeit the whole balance simply continues: nothing is posted.</item>
/// <item>The remaining balance is every ledger entry dated on or before the cycle end, less what earlier cycle ends of
/// the same rule forfeited or expired. Cycle-end entries already posted are not read: each cycle end is recalculated
/// from the leave itself, so leave or accruals posted late for an old cycle correct its forfeit.</item>
/// <item>Carry forward (only with Allow Carry Forward): nothing when the remaining balance is below the Carry Forward
/// Balance Threshold (blank or 0: no threshold); otherwise up to Maximum Carry Forward (blank: everything; 0: nothing).
/// The rest of a positive balance is forfeited the day after the cycle end. A negative balance is left as it is.</item>
/// <item>Expiry: carried units can be used until the cycle end plus Carry Forward Expiry Period days, but never after
/// the next cycle ends. Leave dated in that window uses carried units first; whatever is left of them is forfeited the
/// day after the expiry date, posted in advance so later leave cannot count on it (it is recalculated as leave
/// changes). Blank expiry: carried units never expire.</item>
/// <item>A stored result keeps the settings it was made with (later rule edits apply to later cycle ends only), and a
/// stored result whose forfeit date is before <see cref="CycleEndInput.OpenFrom"/> is kept unchanged.</item>
/// <item>Employment that ended before a cycle end stops the closing (termination is handled separately).</item>
/// </list>
/// </summary>
public static class CycleEndCalculator
{
    public static IReadOnlyList<CycleEndResult> Calculate(CycleEndInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var type = input.LeaveType;
        if (LeaveCycle.For(type, input.JoiningDate, input.CycleStartDates) is not { } cycles)
        {
            // Without cycles nothing can be recalculated; keep what is stored.
            return input.Stored;
        }

        var stored = input.Stored.ToDictionary(r => (r.LeaveTypeRuleId, r.CycleEndDate));
        var results = new List<CycleEndResult>();
        foreach (var rule in type.Rules.OrderBy(r => r.DeductionPriority))
        {
            var entries = input.Ledger.Where(e => e.LeaveTypeRuleId == rule.Id && !e.IsCycleEnd).ToList();
            var removedEarlier = 0m;   // forfeited and expired by earlier cycle ends of this rule
            for (var cycle = cycles.Containing(input.LeaveStartDate); cycle.End < input.Today; cycle = cycles.Containing(cycle.End.AddDays(1)))
            {
                if (input.EmploymentEndDate is DateOnly ended && ended < cycle.End)
                {
                    break;
                }

                var existing = stored.GetValueOrDefault((rule.Id, cycle.End));
                CycleEndResult? result;
                if (existing is not null && input.OpenFrom is DateOnly open && existing.ForfeitDate < open)
                {
                    result = existing;
                }
                else if (existing is null && !rule.ForfeitUnusedLeave)
                {
                    result = null;
                }
                else
                {
                    var settings = existing?.Settings ?? CycleEndSettings.Of(rule);
                    var next = cycles.Containing(cycle.End.AddDays(1));
                    result = Close(type.Id, rule.Id, cycle, next, settings, entries, removedEarlier);
                    if (existing is null && result.IsEmpty)
                    {
                        // Nothing to record; a later pass records it if late entries give it a balance.
                        result = null;
                    }
                }

                if (result is not null)
                {
                    results.Add(result);
                    removedEarlier += result.Forfeited + result.Expired;
                }
            }
        }

        return results;
    }

    private static CycleEndResult Close(
        int leaveTypeId,
        int ruleId,
        CycleWindow cycle,
        CycleWindow next,
        CycleEndSettings settings,
        IReadOnlyList<CycleEndLedgerEntry> entries,
        decimal removedEarlier)
    {
        var remaining = entries.Where(e => e.EffectiveDate <= cycle.End).Sum(e => e.Units) - removedEarlier;
        if (remaining <= 0m)
        {
            return new(leaveTypeId, ruleId, cycle.Start, cycle.End, settings, remaining, 0m, null, 0m, 0m, 0m);
        }

        var carried = 0m;
        if (settings.AllowCarryForward
            && !(settings.CarryForwardBalanceThreshold is decimal threshold && threshold > 0m && remaining < threshold))
        {
            carried = Math.Min(remaining, settings.MaxCarryForward ?? remaining);
        }

        DateOnly? expiry = null;
        var used = 0m;
        var expired = 0m;
        if (carried > 0m && settings.CarryForwardExpiryDays is int days)
        {
            var date = cycle.End.AddDays(days);
            expiry = date < next.End ? date : next.End;

            // Leave taken (or encashed, or moved out by a scheme change) in the window uses carried units first;
            // reversals give them back.
            var taken = -entries
                .Where(e => (e.EntryType is LedgerEntryType.Taken or LedgerEntryType.Encashed || e.IsSchemeChangeOut)
                    && e.EffectiveDate > cycle.End && e.EffectiveDate <= expiry)
                .Sum(e => e.Units);
            used = Math.Clamp(taken, 0m, carried);
            expired = carried - used;
        }

        return new(leaveTypeId, ruleId, cycle.Start, cycle.End, settings, remaining, carried, expiry, used, remaining - carried, expired);
    }
}
