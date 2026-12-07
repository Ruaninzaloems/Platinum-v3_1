namespace Platinum.Leave.Domain.Configuration.PublicHolidays;

/// <summary>
/// A configured public holiday: one row of the existing EMS table dbo.Const_Holiday, reused without schema changes.
/// <para>
/// V2 rule: the holiday applies on its day and month in every year Y with CalendarYearFrom &lt;= Y &lt;= CalendarYearTo,
/// when Enabled. HolidayDate holds the day and month in the CalendarYearFrom year at midnight. TaxYear and DayTypeID
/// are legacy columns that play no part in V2: TaxYear is written as "From/To" on insert and when the year range
/// changes (otherwise preserved); DayTypeID is NULL on insert and preserved on edit.
/// </para>
/// </summary>
public sealed class PublicHoliday
{
    private PublicHoliday()
    {
    }

    /// <summary>Const_Holiday.Holiday_ID.</summary>
    public int Id { get; private set; }

    /// <summary>Const_Holiday.HolidayDesc.</summary>
    public string Description { get; private set; } = string.Empty;

    public DateTime HolidayDate { get; private set; }

    public bool Enabled { get; private set; }

    public DateTime DateCaptured { get; private set; }

    public int CapturerId { get; private set; }

    public DateTime? DateModified { get; private set; }

    public int? ModifierId { get; private set; }

    /// <summary>Legacy; not used by V2.</summary>
    public int? DayTypeId { get; private set; }

    /// <summary>Legacy; not used by V2 to decide applicability.</summary>
    public string? TaxYear { get; private set; }

    public string? CalendarYearFrom { get; private set; }

    public string? CalendarYearTo { get; private set; }

    public HolidayYearRange YearRange => HolidayYearRange.Parse(CalendarYearFrom, CalendarYearTo);

    public int Month => HolidayDate.Month;

    public int Day => HolidayDate.Day;

    /// <summary>
    /// Opaque concurrency version for clients: the DateModified ticks, or the negated DateCaptured ticks while the
    /// row has never been modified (so "never modified" can never equal a modified state).
    /// </summary>
    public long Version => DateModified?.Ticks ?? -DateCaptured.Ticks;

    /// <summary>The source system's last write time (DateModified, else DateCaptured) as stored.</summary>
    public DateTime LastChanged => DateModified ?? DateCaptured;

    public int LastChangedBy => ModifierId ?? CapturerId;

    /// <summary>The holiday's date in <paramref name="year"/>, when its year range includes that year and the date exists (29 February only in leap years).</summary>
    public DateOnly? OccurrenceIn(int year)
    {
        if (!YearRange.Contains(year) || (Month == 2 && Day == 29 && !DateTime.IsLeapYear(year)))
        {
            return null;
        }

        return new DateOnly(year, Month, Day);
    }

    /// <summary>Configured dates before <paramref name="today"/> on which this holiday applies (none when disabled or invalid).</summary>
    public IEnumerable<DateOnly> AppliedDatesBefore(DateOnly today)
    {
        if (!Enabled || !YearRange.IsValid)
        {
            yield break;
        }

        var range = YearRange;
        for (var year = range.From; year <= Math.Min(range.To, today.Year); year++)
        {
            if (OccurrenceIn(year) is DateOnly date && date < today)
            {
                yield return date;
            }
        }
    }

    /// <summary>Two enabled holidays on the same day and month whose year ranges overlap cannot both exist.</summary>
    public bool ConflictsWith(PublicHoliday other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return other.Id != Id
            && Enabled
            && other.Enabled
            && Month == other.Month
            && Day == other.Day
            && YearRange.Overlaps(other.YearRange);
    }

    /// <summary>True when saving <paramref name="details"/> would store exactly what is stored now.</summary>
    public bool HasSameValues(PublicHolidayDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return string.Equals(Description, details.TrimmedDescription, StringComparison.Ordinal)
            && Enabled == details.Enabled
            && details is { YearFrom: int from, YearTo: int to, Month: int month, Day: int day }
            && string.Equals(CalendarYearFrom, HolidayYearRange.Format(from), StringComparison.Ordinal)
            && string.Equals(CalendarYearTo, HolidayYearRange.Format(to), StringComparison.Ordinal)
            && HolidayDate == StoredDate(from, month, day);
    }

    /// <summary>A new holiday from validated <paramref name="details"/>, captured by <paramref name="userId"/>.</summary>
    public static PublicHoliday Create(PublicHolidayDetails details, int userId, DateTime capturedAt)
    {
        ArgumentNullException.ThrowIfNull(details);
        var (from, to, month, day) = Required(details);
        return new PublicHoliday
        {
            Description = details.TrimmedDescription!,
            HolidayDate = StoredDate(from, month, day),
            Enabled = details.Enabled,
            DateCaptured = LegacyDateTime.Round(capturedAt),
            CapturerId = userId,
            DayTypeId = null,
            TaxYear = TaxYearOf(from, to),
            CalendarYearFrom = HolidayYearRange.Format(from),
            CalendarYearTo = HolidayYearRange.Format(to),
        };
    }

    /// <summary>
    /// A copy carrying validated <paramref name="details"/> as modified by <paramref name="userId"/>. Id, DateCaptured,
    /// CapturerId and DayTypeId are preserved; TaxYear is rewritten only when the stored year range text changes.
    /// <paramref name="modifiedAt"/> must already be the next stamp (see <see cref="LegacyDateTime.NextAfter"/>).
    /// </summary>
    public PublicHoliday WithChanges(PublicHolidayDetails details, int userId, DateTime modifiedAt)
    {
        ArgumentNullException.ThrowIfNull(details);
        var (from, to, month, day) = Required(details);
        var yearFrom = HolidayYearRange.Format(from);
        var yearTo = HolidayYearRange.Format(to);
        var rangeChanged = !string.Equals(CalendarYearFrom, yearFrom, StringComparison.Ordinal)
            || !string.Equals(CalendarYearTo, yearTo, StringComparison.Ordinal);

        return new PublicHoliday
        {
            Id = Id,
            Description = details.TrimmedDescription!,
            HolidayDate = StoredDate(from, month, day),
            Enabled = details.Enabled,
            DateCaptured = DateCaptured,
            CapturerId = CapturerId,
            DateModified = modifiedAt,
            ModifierId = userId,
            DayTypeId = DayTypeId,
            TaxYear = rangeChanged ? TaxYearOf(from, to) : TaxYear,
            CalendarYearFrom = yearFrom,
            CalendarYearTo = yearTo,
        };
    }

    /// <summary>
    /// The earliest date before <paramref name="today"/> on which <paramref name="before"/> and <paramref name="after"/>
    /// disagree about a configured holiday, or null when the change only affects today and later. Observed Mondays
    /// derive from configured dates, so they change only when these do.
    /// </summary>
    public static DateOnly? FirstPastDifference(PublicHoliday? before, PublicHoliday after, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(after);
        var old = before?.AppliedDatesBefore(today).ToHashSet() ?? [];
        var now = after.AppliedDatesBefore(today).ToHashSet();
        old.SymmetricExceptWith(now);
        return old.Count == 0 ? null : old.Min();
    }

    private static DateTime StoredDate(int from, int month, int day) => new(from, month, day, 0, 0, 0, DateTimeKind.Unspecified);

    private static string TaxYearOf(int from, int to) => $"{HolidayYearRange.Format(from)}/{HolidayYearRange.Format(to)}";

    private static (int From, int To, int Month, int Day) Required(PublicHolidayDetails details)
    {
        if (details is not { YearFrom: int from, YearTo: int to, Month: int month, Day: int day } || string.IsNullOrEmpty(details.TrimmedDescription))
        {
            throw new ArgumentException("Validate the details before applying them.", nameof(details));
        }

        return (from, to, month, day);
    }
}
