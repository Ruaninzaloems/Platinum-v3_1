using System.Data.SqlTypes;

namespace Platinum.Leave.Domain.Configuration.PublicHolidays;

/// <summary>
/// Const_Holiday's audit columns are SQL Server <c>datetime</c>, which stores time in 1/300-second units. Values are
/// rounded the same way SqlClient rounds a <c>datetime</c> parameter so what V2 holds equals what is stored.
/// </summary>
public static class LegacyDateTime
{
    private static readonly int UnitsPerDay = SqlDateTime.SQLTicksPerHour * 24;

    /// <summary><paramref name="value"/> rounded to <c>datetime</c> precision (Kind preserved).</summary>
    public static DateTime Round(DateTime value) => DateTime.SpecifyKind(new SqlDateTime(value).Value, value.Kind);

    /// <summary>
    /// The DateModified to write: <paramref name="now"/> at <c>datetime</c> precision, but always strictly later than
    /// <paramref name="previous"/> (the row's current DateModified, or DateCaptured when never modified). Two saves in
    /// the same 1/300 second therefore still produce different stored values, so the concurrency token always moves.
    /// </summary>
    public static DateTime NextAfter(DateTime now, DateTime previous)
    {
        var candidate = Round(now);
        var floor = Round(previous);
        return candidate > floor ? candidate : DateTime.SpecifyKind(OneUnitAfter(floor), now.Kind);
    }

    private static DateTime OneUnitAfter(DateTime value)
    {
        var stored = new SqlDateTime(value);
        var dayTicks = stored.DayTicks;
        var timeTicks = stored.TimeTicks + 1;
        if (timeTicks >= UnitsPerDay)
        {
            dayTicks++;
            timeTicks = 0;
        }

        return new SqlDateTime(dayTicks, timeTicks).Value;
    }
}
