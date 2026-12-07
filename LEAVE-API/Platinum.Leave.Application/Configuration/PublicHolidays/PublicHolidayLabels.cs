using System.Globalization;
using Platinum.Leave.Domain.Configuration.PublicHolidays;

namespace Platinum.Leave.Application.Configuration.PublicHolidays;

/// <summary>Display text for public holidays, shared by the API, history and exports.</summary>
public static class PublicHolidayLabels
{
    // Invariant culture names are English and need no locale data (Linux hosts may run in invariant mode).
    private static readonly DateTimeFormatInfo Display = CultureInfo.InvariantCulture.DateTimeFormat;

    /// <summary>"Every year from 2026", "Only in 2026", "2024 to 2030", or "Needs correction".</summary>
    public static string Applicability(HolidayYearRange range)
    {
        ArgumentNullException.ThrowIfNull(range);
        if (!range.IsValid)
        {
            return "Needs correction";
        }

        return range.IsOpenEnded ? $"Every year from {HolidayYearRange.Format(range.From)}"
            : range.IsSingleYear ? $"Only in {HolidayYearRange.Format(range.From)}"
            : $"{HolidayYearRange.Format(range.From)} to {HolidayYearRange.Format(range.To)}";
    }

    /// <summary>"25 December".</summary>
    public static string DayMonth(int month, int day) =>
        $"{day.ToString(CultureInfo.InvariantCulture)} {Display.GetMonthName(month)}";

    public static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string Weekday(DateOnly date) => Display.GetDayName(date.DayOfWeek);

    public static string Status(bool enabled) => enabled ? "Enabled" : "Disabled";

    /// <summary>A stored source timestamp as stored (no time zone conversion; legacy rows hold local time).</summary>
    public static string Stored(DateTime value) => value.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
}
