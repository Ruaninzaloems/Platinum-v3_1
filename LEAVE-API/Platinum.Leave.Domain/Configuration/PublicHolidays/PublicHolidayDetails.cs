namespace Platinum.Leave.Domain.Configuration.PublicHolidays;

/// <summary>
/// The user-editable values of a public holiday. The applicability choice on the page ("every year from", "only in",
/// "year range") is expressed as <see cref="YearFrom"/>/<see cref="YearTo"/> (9999 = every year).
/// </summary>
public sealed record PublicHolidayDetails(
    string? Description,
    int? Month,
    int? Day,
    int? YearFrom,
    int? YearTo,
    bool Enabled)
{
    /// <summary>Const_Holiday.HolidayDesc is varchar(200); the stored byte length is checked separately.</summary>
    public const int DescriptionMaxLength = 200;

    public const string LeapDayMessage =
        "29 February is stored in the Year From, so Year From must be a leap year (for example 2028). " +
        "The holiday then applies only in the leap years within the range.";

    public string? TrimmedDescription => Description?.Trim();

    /// <summary>Checks the values on their own; overlap with other holidays and storage encoding are checked separately.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();

        var description = TrimmedDescription;
        if (string.IsNullOrEmpty(description))
        {
            errors.Add(new(nameof(Description), "Description is required."));
        }
        else if (description.Length > DescriptionMaxLength)
        {
            errors.Add(new(nameof(Description), $"Description cannot be longer than {DescriptionMaxLength} characters."));
        }

        ValidateDayAndMonth(errors);
        ValidateYears(errors);

        return errors;
    }

    private void ValidateDayAndMonth(List<FieldError> errors)
    {
        if (Month is not int month)
        {
            errors.Add(new(nameof(Month), "Month is required."));
        }
        else if (month is < 1 or > 12)
        {
            errors.Add(new(nameof(Month), "Month must be between 1 and 12."));
        }

        if (Day is not int day)
        {
            errors.Add(new(nameof(Day), "Day is required."));
        }
        else if (Month is int m and >= 1 and <= 12)
        {
            // February allows 29 here; whether the year allows it is checked with the years.
            var maxDay = m == 2 ? 29 : DateTime.DaysInMonth(2001, m);
            if (day < 1 || day > maxDay)
            {
                errors.Add(new(nameof(Day), $"Day must be between 1 and {maxDay} for the selected month."));
            }
        }
        else if (day is < 1 or > 31)
        {
            errors.Add(new(nameof(Day), "Day must be between 1 and 31."));
        }
    }

    private void ValidateYears(List<FieldError> errors)
    {
        var fromValid = Year(errors, nameof(YearFrom), "Year From", YearFrom);
        var toValid = Year(errors, nameof(YearTo), "Year To", YearTo);
        if (fromValid && toValid && YearFrom > YearTo)
        {
            errors.Add(new(nameof(YearTo), "Year To cannot be before Year From."));
        }

        if (fromValid && Month == 2 && Day == 29 && !DateTime.IsLeapYear(YearFrom!.Value))
        {
            errors.Add(new(nameof(YearFrom), LeapDayMessage));
        }
    }

    private static bool Year(List<FieldError> errors, string field, string label, int? value)
    {
        if (value is not int year)
        {
            errors.Add(new(field, $"{label} is required."));
            return false;
        }

        if (year is < HolidayYearRange.MinYear or > HolidayYearRange.MaxYear)
        {
            errors.Add(new(field, $"{label} must be a four-digit year between {HolidayYearRange.MinYear} and {HolidayYearRange.MaxYear}."));
            return false;
        }

        return true;
    }
}
