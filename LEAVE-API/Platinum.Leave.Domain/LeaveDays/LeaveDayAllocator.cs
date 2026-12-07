namespace Platinum.Leave.Domain.LeaveDays;

/// <summary>
/// Units that change a balance from a date on: a credit (accrual, opening balance, positive adjustment), or a cycle-end
/// forfeit or expiry (negative) or its reversal.
/// </summary>
public sealed record DatedCredit(DateOnly Date, decimal Units);

/// <summary>
/// A balance that leave can be taken from: one Leave Type rule (deduction priority) and what is available in it on the
/// first requested date. <see cref="LaterCredits"/> are credits dated after that date: a credit serves leave dated on or
/// after its own date only (accrual design A2), so each becomes usable from its date onwards.
/// </summary>
public sealed record AllocationBucket(int LeaveTypeRuleId, int DeductionPriority, decimal Available, IReadOnlyList<DatedCredit>? LaterCredits = null);

/// <summary>
/// How far the request may take a balance below zero once every bucket is used up, and which bucket carries the
/// negative. <see cref="Remaining"/> null means no limit. Which bucket carries it is configuration the caller decides.
/// </summary>
public sealed record NegativeAllowance(int LeaveTypeRuleId, decimal? Remaining);

/// <summary>Units of one requested date taken from one bucket. <see cref="IsNegative"/> marks units taken below zero.</summary>
public sealed record DayAllocation(DateOnly Date, int LeaveTypeRuleId, decimal Units, bool IsNegative);

/// <summary>The split of a request over buckets, or how many units could not be covered.</summary>
public sealed record AllocationResult(IReadOnlyList<DayAllocation> Allocations, decimal Shortfall)
{
    public bool Succeeded => Shortfall == 0m;
}

/// <summary>
/// Splits charged leave units over the Leave Type's buckets in deduction priority order (V3 §9, §37): dates are taken
/// in date order, and each takes from the lowest-priority-number bucket that still has a positive balance, moving to
/// the next when it runs out (one date can be split over two buckets). A bucket's later credits join its balance from
/// their own date. When every bucket is used up, the rest goes into the negative allowance, if any; whatever is still
/// left is the shortfall and nothing is allocated.
/// <para>Which buckets apply (e.g. service bands) and the balances themselves are worked out by the caller.</para>
/// </summary>
public static class LeaveDayAllocator
{
    public static AllocationResult Allocate(
        IReadOnlyList<LeaveDayCharge> days,
        IReadOnlyList<AllocationBucket> buckets,
        NegativeAllowance? negativeAllowance)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(buckets);
        if (buckets.Select(bucket => bucket.LeaveTypeRuleId).Distinct().Count() != buckets.Count)
        {
            throw new ArgumentException("Each rule may appear only once.", nameof(buckets));
        }

        if (negativeAllowance is not null && buckets.All(bucket => bucket.LeaveTypeRuleId != negativeAllowance.LeaveTypeRuleId))
        {
            throw new ArgumentException("The negative allowance must belong to one of the buckets.", nameof(negativeAllowance));
        }

        var ordered = buckets.OrderBy(bucket => bucket.DeductionPriority).ThenBy(bucket => bucket.LeaveTypeRuleId).ToList();
        // The running balance may be negative; only the positive part can be taken.
        var balance = ordered.Select(bucket => bucket.Available).ToArray();
        var pendingCredits = ordered
            .Select(bucket => new Queue<DatedCredit>((bucket.LaterCredits ?? []).OrderBy(credit => credit.Date)))
            .ToArray();
        var negativeLeft = negativeAllowance?.Remaining;
        var allocations = new List<DayAllocation>();
        var shortfall = 0m;

        foreach (var day in days.Where(day => day.ChargedUnits > 0m).OrderBy(day => day.Date))
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                while (pendingCredits[i].TryPeek(out var credit) && credit.Date <= day.Date)
                {
                    balance[i] += pendingCredits[i].Dequeue().Units;
                }
            }

            var needed = day.ChargedUnits;
            for (var i = 0; i < ordered.Count && needed > 0m; i++)
            {
                var taken = Math.Min(needed, Math.Max(balance[i], 0m));
                if (taken > 0m)
                {
                    balance[i] -= taken;
                    needed -= taken;
                    allocations.Add(new DayAllocation(day.Date, ordered[i].LeaveTypeRuleId, taken, IsNegative: false));
                }
            }

            if (needed > 0m && negativeAllowance is not null)
            {
                var taken = negativeLeft is decimal left ? Math.Min(needed, left) : needed;
                if (taken > 0m)
                {
                    negativeLeft = negativeLeft - taken;
                    needed -= taken;
                    allocations.Add(new DayAllocation(day.Date, negativeAllowance.LeaveTypeRuleId, taken, IsNegative: true));
                }
            }

            shortfall += needed;
        }

        return shortfall > 0m ? new AllocationResult([], shortfall) : new AllocationResult(allocations, 0m);
    }
}
