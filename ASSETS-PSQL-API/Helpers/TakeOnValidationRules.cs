using System.Globalization;

namespace AssetManagement.Helpers;

public static class TakeOnValidationRules
{
    public static (string? MonthError, string? YearError) ValidateUsefulLifePair(
        string label,
        string? monthsText,
        string? yearsText,
        bool required)
    {
        var monthsMissing = IsMissing(monthsText);
        var yearsMissing = IsMissing(yearsText);

        if (monthsMissing && yearsMissing)
        {
            return required
                ? ($"{label} Month Component is required", $"{label} Year Component is required")
                : (null, null);
        }

        if (monthsMissing)
            return ($"{label} Month Component is required when the Year Component is supplied", null);

        if (yearsMissing)
            return (null, $"{label} Year Component is required when the Month Component is supplied");

        if (!decimal.TryParse(monthsText!.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var months)
            || !decimal.TryParse(yearsText!.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var years))
            return (null, null);

        var calculatedYears = months / 12m;
        if (Math.Abs(calculatedYears - years) <= 0.00000001m)
            return (null, null);

        return (
            null,
            $"{label} Year Component ({Format(years)}) must equal the Month Component divided by 12 ({Format(calculatedYears)} years from {Format(months)} months)");
    }

    public static bool IsMissing(string? value)
        => string.IsNullOrWhiteSpace(value)
           || string.Equals(value.Trim(), "NULL", StringComparison.OrdinalIgnoreCase);

    private static string Format(decimal value)
        => value.ToString("0.########", CultureInfo.InvariantCulture);
}