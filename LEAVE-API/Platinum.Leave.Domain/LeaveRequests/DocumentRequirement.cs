using System.Globalization;
using Platinum.Leave.Domain.Configuration.LeaveTypes;
using Platinum.Leave.Domain.LeaveDays;

namespace Platinum.Leave.Domain.LeaveRequests;

/// <summary>The Leave Type's supporting-document settings (V3 §8 "Mandatory Document Configuration").</summary>
public sealed record DocumentRule(bool DocumentRequired, decimal? AfterDays, int? AfterOccurrences, int? OccurrencePeriodWeeks)
{
    public static DocumentRule For(LeaveType leaveType)
    {
        ArgumentNullException.ThrowIfNull(leaveType);
        return new DocumentRule(
            leaveType.DocumentRequired,
            leaveType.DocumentRequiredAfterDays,
            leaveType.DocumentRequiredAfterOccurrences,
            leaveType.DocumentOccurrencePeriodWeeks);
    }

    /// <summary>The occurrence condition applies only when both the count and its period are set.</summary>
    public bool CountsOccurrences => DocumentRequired && AfterOccurrences is not null && OccurrencePeriodWeeks is > 0;
}

/// <summary>Whether this request needs a supporting document, and why (shown to the capturer).</summary>
public sealed record DocumentRequirement(bool Required, string? Reason)
{
    public const string MissingMessage = "A supporting document is required based on the Leave Type document configuration.";

    public static DocumentRequirement NotRequired { get; } = new(false, null);
}

/// <summary>
/// V3 §8. Document Required = No: never mandatory. Yes with neither condition set: always mandatory. Yes with
/// conditions: mandatory when ANY configured condition is met -
/// <list type="bullet">
/// <item>Days: the request's leave days are greater than or equal to Document Required After (Days). (§8 says "greater
/// than or equal"; the field description says "exceeds" - §8 is applied; engine open item 11.)</item>
/// <item>Occurrences: the employee's requests of this Leave Type (drafts included; not declined or cancelled) starting in
/// the Occurrences Period (Weeks) up to this request's start date, this request included, exceed Document Required After
/// Occurrences: "after 2 occurrences in 8 weeks" means the third request within 8 weeks needs a document (agreed
/// 2026-10-29).</item>
/// </list>
/// Leave days are the charged days; for Leave Types kept in hours, the number of dates on which hours are charged.
/// </summary>
public static class DocumentRequirements
{
    public static DocumentRequirement Evaluate(DocumentRule rule, LeaveDayCalculation calculation, int occurrencesIncludingThis)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(calculation);
        if (!rule.DocumentRequired)
        {
            return DocumentRequirement.NotRequired;
        }

        if (rule.AfterDays is null && !rule.CountsOccurrences)
        {
            return new DocumentRequirement(true, "This leave type always requires a supporting document.");
        }

        var days = LeaveDays(calculation);
        if (rule.AfterDays is decimal afterDays && days >= afterDays)
        {
            return new DocumentRequirement(true,
                $"A supporting document is required for {Number(afterDays)} or more days of this leave type ({Number(days)} requested).");
        }

        if (rule.CountsOccurrences && occurrencesIncludingThis > rule.AfterOccurrences)
        {
            return new DocumentRequirement(true,
                $"This is occurrence {occurrencesIncludingThis.ToString(CultureInfo.InvariantCulture)} of this leave type in {rule.OccurrencePeriodWeeks!.Value.ToString(CultureInfo.InvariantCulture)} weeks; " +
                $"a supporting document is required after {rule.AfterOccurrences!.Value.ToString(CultureInfo.InvariantCulture)}.");
        }

        return DocumentRequirement.NotRequired;
    }

    /// <summary>Charged days; for hour-based leave, the number of dates with hours charged.</summary>
    public static decimal LeaveDays(LeaveDayCalculation calculation)
    {
        ArgumentNullException.ThrowIfNull(calculation);
        return calculation.Rules.Unit == BalanceUnit.Hours
            ? calculation.Days.Count(day => day.ChargedUnits > 0m)
            : calculation.TotalUnits;
    }

    private static string Number(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
