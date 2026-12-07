namespace Platinum.Leave.Domain.Configuration.PublicHolidays;

/// <summary>Why a date is a public holiday: a configured holiday occurrence, or the Monday observed for one on a Sunday.</summary>
/// <param name="ConfiguredDate">The configured occurrence; for an observed Monday, the Sunday it is observed for.</param>
public sealed record HolidaySource(int HolidayId, string Description, DateOnly ConfiguredDate, bool IsObserved);

/// <summary>One distinct public holiday date and every reason it is one (configured sources first).</summary>
public sealed record ResolvedHoliday(DateOnly Date, IReadOnlyList<HolidaySource> Sources)
{
    public bool IsConfigured => Sources.Any(source => !source.IsObserved);

    /// <summary>Only an automatically observed Monday, not separately configured.</summary>
    public bool IsObservedOnly => !IsConfigured;
}

/// <summary>
/// The V2 public holiday rule. A configured holiday applies on its day and month in each year Y with
/// CalendarYearFrom &lt;= Y &lt;= CalendarYearTo while Enabled; records with an unusable year range are ignored.
/// When an applying occurrence falls on a Sunday, the following Monday is also a public holiday (the Sunday stays one).
/// Observed Mondays are derived only from configured occurrences, never shift further (no Tuesday when Monday is already
/// a holiday), never arise from Saturdays, and use the Sunday's own year range: the Monday may fall outside it, including
/// in the next year. Every date is returned once, however many reasons it has.
/// </summary>
public static class PublicHolidayResolver
{
    public static IReadOnlyList<ResolvedHoliday> Resolve(IEnumerable<PublicHoliday> holidays, DateOnly from, DateOnly to)
    {
        ArgumentNullException.ThrowIfNull(holidays);
        if (to < from)
        {
            throw new ArgumentException("The range end cannot be before its start.", nameof(to));
        }

        // A Monday at the start of the range may be observed for the Sunday just before it.
        var lookBack = from == DateOnly.MinValue ? from : from.AddDays(-1);
        var byDate = new SortedDictionary<DateOnly, List<HolidaySource>>();

        foreach (var holiday in holidays)
        {
            var range = holiday.YearRange;
            if (!holiday.Enabled || !range.IsValid)
            {
                continue;
            }

            var firstYear = Math.Max(range.From, lookBack.Year);
            var lastYear = Math.Min(range.To, to.Year);
            for (var year = firstYear; year <= lastYear; year++)
            {
                if (holiday.OccurrenceIn(year) is not DateOnly date || date < lookBack || date > to)
                {
                    continue;
                }

                if (date >= from)
                {
                    Add(byDate, date, new HolidaySource(holiday.Id, holiday.Description, date, IsObserved: false));
                }

                if (date.DayOfWeek == DayOfWeek.Sunday && date < DateOnly.MaxValue)
                {
                    var monday = date.AddDays(1);
                    if (monday >= from && monday <= to)
                    {
                        Add(byDate, monday, new HolidaySource(holiday.Id, holiday.Description, date, IsObserved: true));
                    }
                }
            }
        }

        return [.. byDate.Select(entry => new ResolvedHoliday(
            entry.Key,
            [.. entry.Value
                .OrderBy(source => source.IsObserved)
                .ThenBy(source => source.ConfiguredDate)
                .ThenBy(source => source.HolidayId)]))];
    }

    private static void Add(SortedDictionary<DateOnly, List<HolidaySource>> byDate, DateOnly date, HolidaySource source)
    {
        if (!byDate.TryGetValue(date, out var sources))
        {
            byDate[date] = sources = [];
        }

        sources.Add(source);
    }
}
