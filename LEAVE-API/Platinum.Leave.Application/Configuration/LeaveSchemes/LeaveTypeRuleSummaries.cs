using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using static Platinum.Leave.Application.Configuration.LeaveTypes.LeaveTypeLabels;

namespace Platinum.Leave.Application.Configuration.LeaveSchemes;

/// <summary>
/// One-line descriptions of a Leave Type's rules for the scheme grid. Schemes inherit these rules unchanged, so the text
/// is always derived from the Leave Type, never stored on the scheme.
/// </summary>
public static class LeaveTypeRuleSummaries
{
    /// <summary>Rules still in force on <paramref name="today"/> or later, in deduction order.</summary>
    public static IReadOnlyList<LeaveTypeRule> CurrentRules(LeaveType type, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(type);
        return [.. type.Rules.Where(rule => rule.EndDate >= today).OrderBy(rule => rule.DeductionPriority).ThenBy(rule => rule.StartDate)];
    }

    /// <summary>e.g. "P1: 1.3333 days monthly; P2: 1 hour per 17 hours worked".</summary>
    public static string Accrual(LeaveType type, DateOnly today)
    {
        var rules = CurrentRules(type, today);
        if (rules.Count == 0)
        {
            return "No current deduction priorities";
        }

        var unit = UnitWord(type.BalanceUnit);
        return string.Join("; ", rules.Select(rule => $"P{rule.DeductionPriority}: " + (rule.AccrualInterval.IsWorkedBased()
            ? $"{Number(rule.AccrualAmount)} {unit} per {Number(rule.AccrualPerUnitsWorked)} {WorkedUnitWord(rule.AccrualInterval)} worked"
            : $"{Number(rule.AccrualAmount)} {unit} {Of(rule.AccrualInterval).ToLowerInvariant()}")));
    }

    /// <summary>e.g. "P1: carry forward max 5 days, expires after 180 days, rest forfeited; P2: no forfeit, balance carries forward".</summary>
    public static string Forfeit(LeaveType type, DateOnly today)
    {
        var rules = CurrentRules(type, today);
        if (rules.Count == 0)
        {
            return "No current deduction priorities";
        }

        var unit = UnitWord(type.BalanceUnit);
        return string.Join("; ", rules.Select(rule =>
        {
            // Carry-forward rules exist only for forfeited leave; without forfeit the whole balance carries forward.
            var parts = new List<string>();
            if (!rule.ForfeitUnusedLeave)
            {
                parts.Add("no forfeit, balance carries forward");
            }
            else if (rule.AllowCarryForward)
            {
                parts.Add(rule.MaxCarryForward is decimal max ? $"carry forward max {Number(max)} {unit}" : "carry forward");
                if (rule.CarryForwardBalanceThreshold is decimal threshold and > 0m)
                {
                    parts.Add($"only from a balance of {Number(threshold)} {unit}");
                }

                if (rule.CarryForwardExpiryDays is int expiry)
                {
                    parts.Add($"expires after {Number(expiry)} days");
                }

                parts.Add("rest forfeited");
            }
            else
            {
                parts.Add("no carry forward, forfeits unused");
            }

            return $"P{rule.DeductionPriority}: {string.Join(", ", parts)}";
        }));
    }
}
