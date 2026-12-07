namespace Platinum.Leave.Domain.Configuration.PublicHolidays;

/// <summary>Kind of row in dbo.Leave_PublicHolidayHistory; values match CK_Leave_PublicHolidayHistory_ChangeType.</summary>
public enum PublicHolidayChangeType : byte
{
    Created = 1,

    /// <summary>Description, day/month or year range changed (Enabled unchanged).</summary>
    Updated = 2,
    Enabled = 3,
    Disabled = 4,

    /// <summary>
    /// The source row exactly as V2 found it, recorded before a V2 change when there is no V2 history yet or the row was
    /// changed outside V2. Its EffectiveDate/ChangedDate are when V2 observed the state, not when any external change
    /// happened, and it has no ChangedBy.
    /// </summary>
    Baseline = 5,
}

/// <summary>
/// Full snapshot of a Const_Holiday row (dbo.Leave_PublicHolidayHistory). Source columns are copied exactly, including
/// the legacy capture/modify metadata, so a later change outside V2 can be detected.
/// </summary>
public sealed class PublicHolidayHistory
{
    private PublicHolidayHistory()
    {
    }

    public long Id { get; private set; }

    public int HolidayId { get; private set; }

    public PublicHolidayChangeType ChangeType { get; private set; }

    /// <summary>Change: the local date the change was made and took effect. Baseline: the local date V2 observed the state.</summary>
    public DateOnly EffectiveDate { get; private set; }

    public string HolidayDesc { get; private set; } = string.Empty;

    public DateTime HolidayDate { get; private set; }

    public bool Enabled { get; private set; }

    public DateTime DateCaptured { get; private set; }

    public int CapturerId { get; private set; }

    public DateTime? DateModified { get; private set; }

    public int? ModifierId { get; private set; }

    public int? DayTypeId { get; private set; }

    public string? TaxYear { get; private set; }

    public string? CalendarYearFrom { get; private set; }

    public string? CalendarYearTo { get; private set; }

    /// <summary>The V2 user who made the change; null for <see cref="PublicHolidayChangeType.Baseline"/>.</summary>
    public int? ChangedBy { get; private set; }

    /// <summary>The V2 user whose action wrote this row (for a baseline: whose save triggered the observation).</summary>
    public int RecordedBy { get; private set; }

    /// <summary>UTC instant recorded. Change: when saved. Baseline: when V2 observed the state.</summary>
    public DateTime ChangedDate { get; private set; }

    public bool IsBaseline => ChangeType == PublicHolidayChangeType.Baseline;

    public HolidayYearRange YearRange => HolidayYearRange.Parse(CalendarYearFrom, CalendarYearTo);

    /// <summary>A change made through V2 by <paramref name="userId"/>.</summary>
    public static PublicHolidayHistory Change(
        PublicHoliday holiday,
        PublicHolidayChangeType changeType,
        DateOnly effectiveDate,
        int userId,
        DateTime changedDate)
    {
        if (changeType == PublicHolidayChangeType.Baseline)
        {
            throw new ArgumentException("Record a baseline with Baseline().", nameof(changeType));
        }

        return Snapshot(holiday, changeType, effectiveDate, userId, userId, changedDate);
    }

    /// <summary>The state V2 found, observed during <paramref name="observedBy"/>'s save; not attributed to anyone.</summary>
    public static PublicHolidayHistory Baseline(PublicHoliday holiday, DateOnly observedOn, int observedBy, DateTime observedAt) =>
        Snapshot(holiday, PublicHolidayChangeType.Baseline, observedOn, changedBy: null, observedBy, observedAt);

    /// <summary>True when every snapshot column equals the current source row.</summary>
    public bool MatchesSource(PublicHoliday holiday)
    {
        ArgumentNullException.ThrowIfNull(holiday);
        return HolidayId == holiday.Id
            && string.Equals(HolidayDesc, holiday.Description, StringComparison.Ordinal)
            && HolidayDate == holiday.HolidayDate
            && Enabled == holiday.Enabled
            && DateCaptured == holiday.DateCaptured
            && CapturerId == holiday.CapturerId
            && DateModified == holiday.DateModified
            && ModifierId == holiday.ModifierId
            && DayTypeId == holiday.DayTypeId
            && string.Equals(TaxYear, holiday.TaxYear, StringComparison.Ordinal)
            && string.Equals(CalendarYearFrom, holiday.CalendarYearFrom, StringComparison.Ordinal)
            && string.Equals(CalendarYearTo, holiday.CalendarYearTo, StringComparison.Ordinal);
    }

    /// <summary>The change type for saving <paramref name="after"/> over <paramref name="before"/>.</summary>
    public static PublicHolidayChangeType ChangeTypeFor(PublicHoliday before, PublicHoliday after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        return before.Enabled == after.Enabled
            ? PublicHolidayChangeType.Updated
            : after.Enabled ? PublicHolidayChangeType.Enabled : PublicHolidayChangeType.Disabled;
    }

    private static PublicHolidayHistory Snapshot(
        PublicHoliday holiday,
        PublicHolidayChangeType changeType,
        DateOnly effectiveDate,
        int? changedBy,
        int recordedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(holiday);
        if (holiday.Id <= 0)
        {
            throw new InvalidOperationException("Save the holiday before recording its history.");
        }

        return new PublicHolidayHistory
        {
            HolidayId = holiday.Id,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            HolidayDesc = holiday.Description,
            HolidayDate = holiday.HolidayDate,
            Enabled = holiday.Enabled,
            DateCaptured = holiday.DateCaptured,
            CapturerId = holiday.CapturerId,
            DateModified = holiday.DateModified,
            ModifierId = holiday.ModifierId,
            DayTypeId = holiday.DayTypeId,
            TaxYear = holiday.TaxYear,
            CalendarYearFrom = holiday.CalendarYearFrom,
            CalendarYearTo = holiday.CalendarYearTo,
            ChangedBy = changedBy,
            RecordedBy = recordedBy,
            ChangedDate = changedDate,
        };
    }
}
