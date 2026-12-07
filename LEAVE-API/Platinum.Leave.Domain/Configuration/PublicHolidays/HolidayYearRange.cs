using System.Globalization;

namespace Platinum.Leave.Domain.Configuration.PublicHolidays;

/// <summary>
/// Const_Holiday.CalendarYearFrom / CalendarYearTo as stored: four-digit text. A holiday applies only when both values
/// are present, numeric, within <see cref="MinYear"/>..<see cref="MaxYear"/> and in order; otherwise the record needs
/// correction and is never treated as applying (in particular, a missing year is not read as "every year").
/// </summary>
public sealed class HolidayYearRange
{
    public const int MinYear = 1900;
    public const int MaxYear = 9999;

    private HolidayYearRange(int from, int to, string? issue)
    {
        From = from;
        To = to;
        Issue = issue;
    }

    /// <summary>First year; meaningful only when <see cref="IsValid"/>.</summary>
    public int From { get; }

    /// <summary>Last year (9999 = every year from <see cref="From"/>); meaningful only when <see cref="IsValid"/>.</summary>
    public int To { get; }

    /// <summary>Why the stored range cannot be used; null when it is valid.</summary>
    public string? Issue { get; }

    public bool IsValid => Issue is null;

    public bool IsSingleYear => IsValid && From == To;

    public bool IsOpenEnded => IsValid && To == MaxYear;

    public bool Contains(int year) => IsValid && From <= year && year <= To;

    /// <summary>True when both ranges are valid and share at least one year.</summary>
    public bool Overlaps(HolidayYearRange other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return IsValid && other.IsValid && From <= other.To && other.From <= To;
    }

    public static HolidayYearRange Parse(string? from, string? to)
    {
        var fromYear = ParseYear(from, "Year From", out var fromIssue);
        var toYear = ParseYear(to, "Year To", out var toIssue);
        if (fromIssue is not null || toIssue is not null)
        {
            return new(0, 0, string.Join(" ", new[] { fromIssue, toIssue }.OfType<string>()));
        }

        return fromYear > toYear
            ? new(fromYear, toYear, $"Year From ({Format(fromYear)}) is after Year To ({Format(toYear)}).")
            : new(fromYear, toYear, null);
    }

    /// <summary>The stored text form of a year: four digits.</summary>
    public static string Format(int year) => year.ToString("D4", CultureInfo.InvariantCulture);

    private static int ParseYear(string? value, string label, out string? issue)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            issue = $"{label} is missing.";
            return 0;
        }

        if (value.Length != 4 || !value.All(char.IsAsciiDigit))
        {
            issue = $"{label} \"{value}\" is not a four-digit year.";
            return 0;
        }

        var year = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        if (year < MinYear)
        {
            issue = $"{label} {value} is before {MinYear}.";
            return 0;
        }

        issue = null;
        return year;
    }
}
