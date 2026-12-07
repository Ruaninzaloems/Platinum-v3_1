using Platinum.Leave.Domain.Configuration.LeaveTypes;

namespace Platinum.Leave.Domain.Accruals;

/// <summary>One leave cycle, or one year of a cycle: both dates inclusive.</summary>
public sealed record CycleWindow(DateOnly Start, DateOnly End)
{
    public bool Contains(DateOnly date) => Start <= date && date <= End;

    public int Days => End.DayNumber - Start.DayNumber + 1;
}

/// <summary>
/// An employee's leave cycles for a Leave Type (V3 "Leave Type Period", accrual design B3). Cycles follow each other
/// with no gap, every <see cref="LengthMonths"/> months from an anchor date:
/// <list type="bullet">
/// <item>Fixed date: the configured Cycle Start Date (a full date, so a cycle longer than 12 months has a fixed start year);</item>
/// <item>Employee start date: the joining date;</item>
/// <item>Calendar year: 1 January (12-month cycles only).</item>
/// </list>
/// Each start is the anchor plus a whole number of cycle lengths, counted from the anchor (never from the previous
/// start), so a cycle anchored on the 31st or on 29 February returns to that day whenever the month has it.
/// <para>
/// Employee start date cycles may also have <b>cycle start dates</b> per employee and Leave Type
/// (docs/employment-change-design.md §6): each one starts a new sequence of cycles on that date, for example when the
/// employee is linked to the Leave Type years after joining. The cycle in progress on that date ends the day before.
/// Fixed-date and calendar-year cycles ignore them.
/// </para>
/// </summary>
public sealed class LeaveCycle
{
    private readonly DateOnly[] restarts;

    private LeaveCycle(DateOnly anchor, int lengthMonths, DateOnly[]? restarts = null)
    {
        Anchor = anchor;
        LengthMonths = lengthMonths;
        this.restarts = restarts ?? [];
    }

    /// <summary>The first anchor: the fixed date, the joining date or 1 January.</summary>
    public DateOnly Anchor { get; }

    public int LengthMonths { get; }

    /// <summary>The cycle start dates that restart the cycles, in date order (employee start date cycles only).</summary>
    public IReadOnlyList<DateOnly> Restarts => restarts;

    /// <summary>
    /// The employee's cycles for the Leave Type, or null when they cannot be worked out: an employee-start-date cycle
    /// without a joining date, or settings that fail Leave Type validation. <paramref name="cycleStartDates"/> apply to
    /// employee start date cycles only.
    /// </summary>
    public static LeaveCycle? For(CycleStartBasis basis, DateOnly? fixedStartDate, int lengthMonths, DateOnly? joiningDate,
        IEnumerable<DateOnly>? cycleStartDates = null)
    {
        if (lengthMonths < 1)
        {
            return null;
        }

        DateOnly? anchor = basis switch
        {
            CycleStartBasis.FixedDate => fixedStartDate,
            CycleStartBasis.EmployeeStartDate => joiningDate,
            CycleStartBasis.CalendarYear when lengthMonths == 12 => new DateOnly(2000, 1, 1),
            _ => null,
        };
        var restarts = basis == CycleStartBasis.EmployeeStartDate && cycleStartDates is not null
            ? cycleStartDates.Distinct().Order().ToArray()
            : null;
        return anchor is DateOnly start ? new LeaveCycle(start, lengthMonths, restarts) : null;
    }

    public static LeaveCycle? For(LeaveType leaveType, DateOnly? joiningDate, IEnumerable<DateOnly>? cycleStartDates = null)
    {
        ArgumentNullException.ThrowIfNull(leaveType);
        return For(leaveType.CycleStartBasis, leaveType.CycleStartDate, leaveType.CycleLengthMonths, joiningDate, cycleStartDates);
    }

    /// <summary>
    /// The cycle that contains <paramref name="date"/>. It runs from the latest cycle start date on or before the date
    /// (or the anchor), and ends no later than the day before the next cycle start date.
    /// </summary>
    public CycleWindow Containing(DateOnly date)
    {
        var anchor = Anchor;
        DateOnly? next = null;
        foreach (var restart in restarts)
        {
            if (restart <= date)
            {
                anchor = restart;
            }
            else
            {
                next = restart;
                break;
            }
        }

        var index = IndexOf(anchor, date, LengthMonths);
        var window = new CycleWindow(Start(anchor, index, LengthMonths), Start(anchor, index + 1, LengthMonths).AddDays(-1));
        return next is DateOnly restartsOn && window.End >= restartsOn ? window with { End = restartsOn.AddDays(-1) } : window;
    }

    /// <summary>
    /// The year of the cycle that contains <paramref name="date"/>: years run every 12 months from the cycle start, and
    /// the last one ends with the cycle (shorter when the cycle length is not a whole number of years).
    /// </summary>
    public CycleWindow YearContaining(DateOnly date)
    {
        var cycle = Containing(date);
        var year = new LeaveCycle(cycle.Start, 12).Containing(date);
        return year.End > cycle.End ? year with { End = cycle.End } : year;
    }

    /// <summary>The first cycle that starts on or after <paramref name="date"/>.</summary>
    public CycleWindow FirstStartingOnOrAfter(DateOnly date)
    {
        var cycle = Containing(date);
        return cycle.Start == date ? cycle : Containing(cycle.End.AddDays(1));
    }

    private static int IndexOf(DateOnly anchor, DateOnly date, int lengthMonths)
    {
        var months = ((date.Year - anchor.Year) * 12) + date.Month - anchor.Month;
        var index = (int)Math.Floor(months / (double)lengthMonths);
        while (Start(anchor, index, lengthMonths) > date)
        {
            index--;
        }

        while (Start(anchor, index + 1, lengthMonths) <= date)
        {
            index++;
        }

        return index;
    }

    private static DateOnly Start(DateOnly anchor, int index, int lengthMonths) => anchor.AddMonths(index * lengthMonths);
}
