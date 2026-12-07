namespace Platinum.Leave.Domain.Configuration;

/// <summary>
/// V3 Leave Setup "Allow Prior Financial Year Processing" (Not Allowed / 1 Month / 2 Months): once the configured
/// period after the start of the current financial year has passed, leave transactions dated in an earlier financial
/// year may no longer be captured, edited or adjusted, so closing balances and encashment values stay fixed.
/// </summary>
public static class FinancialYearLock
{
    /// <summary>The first month of the financial year when AAAA_ConfigSettings FinYearStartMonth is missing (July).</summary>
    public const int DefaultStartMonth = 7;

    public const string Message =
        "Processing of leave transactions for the previous financial year is no longer allowed after the configured cut-off period.";

    /// <summary>
    /// The earliest date that may still be processed on <paramref name="today"/>: the start of the previous financial
    /// year while the prior-year period is open, otherwise the start of the current one.
    /// </summary>
    public static DateOnly EarliestOpenDate(DateOnly today, int startMonth, int priorYearMonths)
    {
        var month = startMonth is >= 1 and <= 12 ? startMonth : DefaultStartMonth;
        var currentStart = new DateOnly(today.Month >= month ? today.Year : today.Year - 1, month, 1);
        return today < currentStart.AddMonths(Math.Max(0, priorYearMonths)) ? currentStart.AddYears(-1) : currentStart;
    }
}
