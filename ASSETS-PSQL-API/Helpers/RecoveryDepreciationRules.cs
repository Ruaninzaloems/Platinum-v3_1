namespace AssetManagement.Helpers;

/// <summary>
/// Pure, database-independent rules for bulk depreciation recovery.
/// Recovery consumes whole days from the current RUL and charges only the
/// depreciable balance, so all callers use the same decimal-safe calculation.
/// </summary>
public static class RecoveryDepreciationRules
{
    public static DateTime PeriodEnd(string financialYear, int period, int financialYearStartMonth = 7)
    {
        if (period is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(period));
        if (financialYearStartMonth is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(financialYearStartMonth));

        var parts = financialYear.Split('/');
        if (parts.Length < 1 || !int.TryParse(parts[0], out var startYear))
            throw new ArgumentException("Financial year must begin with a four-digit year.", nameof(financialYear));

        var month = ((financialYearStartMonth - 1 + period - 1) % 12) + 1;
        var year = startYear + (financialYearStartMonth - 1 + period - 1) / 12;
        return new DateTime(year, month, DateTime.DaysInMonth(year, month));
    }

    public static int RulDays(decimal rulMonths)
        => Math.Max(0, (int)Math.Round(rulMonths / 12m * 365m, MidpointRounding.ToEven));

    public static int RecoverableDays(decimal rulMonths, DateTime fromDate, DateTime periodEnd)
    {
        if (rulMonths <= 0 || periodEnd.Date <= fromDate.Date)
            return 0;
        var elapsed = (periodEnd.Date - fromDate.Date).Days;
        return Math.Min(Math.Max(0, elapsed), RulDays(rulMonths));
    }

    public static decimal Charge(decimal carryingAmount, decimal residualValue, decimal rulMonths, int days)
    {
        var depreciableBalance = Math.Max(0m, carryingAmount - residualValue);
        if (depreciableBalance <= 0 || rulMonths <= 0 || days <= 0)
            return 0m;

        var value = depreciableBalance * 12m / rulMonths / 365m * days;
        return Math.Min(depreciableBalance, Math.Round(Math.Max(0m, value), 8, MidpointRounding.ToEven));
    }

    public static decimal PostRecoveryRul(decimal rulMonths, int days)
        => Math.Max(0m, (RulDays(rulMonths) - Math.Max(0, days)) / 365m * 12m);

    public static decimal PostRecoveryCarrying(decimal carryingAmount, decimal charge)
        => Math.Max(0m, carryingAmount - Math.Max(0m, charge));

    public static decimal PostRecoveryAccumulatedDepreciation(decimal accumulatedDepreciation, decimal charge)
        => Math.Max(0m, accumulatedDepreciation + Math.Max(0m, charge));
}