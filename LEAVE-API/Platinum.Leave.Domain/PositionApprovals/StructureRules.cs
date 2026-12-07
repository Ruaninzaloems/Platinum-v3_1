using System.Globalization;

namespace Platinum.Leave.Domain.PositionApprovals;

/// <summary>Outcome of planning a change: the plan, or why it is refused.</summary>
public sealed record RulesResult<T>(T? Value, string? Error)
    where T : class
{
    public bool Succeeded => Error is null;
}

public static class RulesResult
{
    public static RulesResult<T> Ok<T>(T value)
        where T : class => new(value, null);

    public static RulesResult<T> Fail<T>(string error)
        where T : class => new(null, error);
}

/// <summary>A reporting line to add (the superior's anchor is found or created when it is saved).</summary>
public sealed record NewReportingLine(int SuperiorPositionId, int SubordinatePositionId, DateOnly StartDate, DateOnly? EndDate);

/// <summary>A reporting line whose end changes.</summary>
public sealed record ReportingLineEnd(ReportingLine Line, DateOnly? EndDate);

/// <summary>What one save does to the shared reporting lines; applied in one transaction and one change set.</summary>
public sealed record ReportingLineChange(
    IReadOnlyList<ReportingLineEnd> Ends,
    IReadOnlyList<ReportingLine> Deletes,
    NewReportingLine? Add);

/// <summary>A reporting edge, whatever its origin (stored or planned), for hierarchy checks.</summary>
public sealed record ReportingEdge(int SuperiorPositionId, int SubordinatePositionId, DateOnly StartDate, DateOnly? EndDate)
{
    public bool Covers(DateOnly date) => DatePeriod.Covers(StartDate, EndDate, date);

    public static ReportingEdge From(ReportingLine line) =>
        new(line.SuperiorPositionId, line.SubordinatePositionId, line.StartDate, line.EndDate);
}

/// <summary>Two reporting lines of the same subordinate that overlap (invalid data).</summary>
public sealed record MultipleSuperiorsFinding(int SubordinatePositionId, int FirstSuperiorPositionId, int SecondSuperiorPositionId, DateOnly From);

/// <summary>Positions that report to each other in a loop on <see cref="On"/>.</summary>
public sealed record CycleFinding(IReadOnlyList<int> PositionIds, DateOnly On);

/// <summary>Two acting appointments of one position that overlap (invalid data).</summary>
public sealed record ActingOverlapFinding(int PositionId, ActingAppointment First, ActingAppointment Second);

/// <summary>
/// Rules for changing the SHARED reporting lines from Leave. No backdating: changes take effect today or later.
/// History is kept: a line that started before today is only ever ended. A line that starts today or later has no
/// history yet and may be deleted, which is how a same-day correction replaces a line entered wrongly today.
/// A subordinate has at most one superior on any date, and no position may report (indirectly) to itself.
/// Existing invalid data is never corrected automatically: a change that would have to touch it is refused.
/// </summary>
public static class ReportingLineRules
{
    /// <summary>
    /// <paramref name="subordinatePositionId"/> reports to <paramref name="superiorPositionId"/> (or to nobody, when
    /// null) from <paramref name="effectiveDate"/>. The line in force on that date is ended the day before, or deleted
    /// when it starts on that date (a same-day correction, or a not-yet-effective line being replaced).
    /// </summary>
    public static RulesResult<ReportingLineChange> PlanSuperiorChange(
        IReadOnlyList<ReportingLine> lines,
        int subordinatePositionId,
        int? superiorPositionId,
        DateOnly effectiveDate,
        DateOnly today,
        Func<int, string> name)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(name);

        if (effectiveDate < today)
        {
            return Fail("The effective date cannot be before today.");
        }

        if (superiorPositionId == subordinatePositionId)
        {
            return Fail("A position cannot report to itself.");
        }

        var own = lines.Where(line => line.SubordinatePositionId == subordinatePositionId).ToList();
        var inForce = own.Where(line => line.Covers(effectiveDate)).ToList();
        if (inForce.Count > 1)
        {
            return Fail($"{name(subordinatePositionId)} has more than one reporting line on {Date(effectiveDate)}. " +
                "End or delete the incorrect lines first (see Configuration Exceptions).");
        }

        var later = own.Where(line => line.StartDate > effectiveDate).OrderBy(line => line.StartDate).FirstOrDefault();
        if (later is not null)
        {
            return Fail($"{name(subordinatePositionId)} already reports to {name(later.SuperiorPositionId)} from {Date(later.StartDate)}. " +
                "Delete or change that future reporting line first.");
        }

        var current = inForce.SingleOrDefault();
        if (current is null && superiorPositionId is null)
        {
            return Fail($"{name(subordinatePositionId)} does not report to any position on {Date(effectiveDate)}.");
        }

        if (current is not null && current.SuperiorPositionId == superiorPositionId)
        {
            return Fail($"{name(subordinatePositionId)} already reports to {name(current.SuperiorPositionId)} on {Date(effectiveDate)}.");
        }

        var ends = new List<ReportingLineEnd>();
        var deletes = new List<ReportingLine>();
        if (current is not null)
        {
            if (current.StartDate >= effectiveDate)
            {
                deletes.Add(current);
            }
            else
            {
                ends.Add(new ReportingLineEnd(current, effectiveDate.AddDays(-1)));
            }
        }

        var add = superiorPositionId is int superior
            ? new NewReportingLine(superior, subordinatePositionId, effectiveDate, null)
            : null;
        var change = new ReportingLineChange(ends, deletes, add);

        if (add is not null && CreatesCycle(Apply(lines, change), add.SuperiorPositionId, add.SubordinatePositionId, add.StartDate, add.EndDate))
        {
            return Fail($"{name(add.SuperiorPositionId)} reports (directly or indirectly) to {name(subordinatePositionId)}, " +
                "so this reporting line would make a loop.");
        }

        return RulesResult.Ok(change);
    }

    /// <summary>Moves the end of <paramref name="line"/> (ending it, or changing a later end). Never before today.</summary>
    public static RulesResult<ReportingLineChange> PlanEnd(
        IReadOnlyList<ReportingLine> lines,
        ReportingLine line,
        DateOnly? endDate,
        DateOnly today,
        Func<int, string> name)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(name);

        if (line.EndDate is DateOnly currentEnd && currentEnd < today)
        {
            return Fail("This reporting line has already ended; its history cannot be changed.");
        }

        if (endDate is DateOnly end && end < today)
        {
            return Fail("The end date cannot be before today.");
        }

        if (endDate is DateOnly last && last < line.StartDate)
        {
            return Fail("The end date cannot be before the start date. To remove a line that has not started yet, delete it.");
        }

        if (endDate == line.EndDate)
        {
            return Fail("The end date is unchanged.");
        }

        var clash = lines.FirstOrDefault(other => other.RowId != line.RowId
            && other.SubordinatePositionId == line.SubordinatePositionId
            && DatePeriod.Overlap(line.StartDate, endDate, other.StartDate, other.EndDate));
        if (clash is not null)
        {
            return Fail($"{name(line.SubordinatePositionId)} also reports to {name(clash.SuperiorPositionId)} from {Date(clash.StartDate)}; " +
                "the lines would overlap.");
        }

        var change = new ReportingLineChange([new ReportingLineEnd(line, endDate)], [], null);
        if (endDate is null || (line.EndDate is DateOnly before && endDate > before))
        {
            if (CreatesCycle(Apply(lines, change), line.SuperiorPositionId, line.SubordinatePositionId, line.StartDate, endDate))
            {
                return Fail($"{name(line.SuperiorPositionId)} reports (directly or indirectly) to {name(line.SubordinatePositionId)} " +
                    "in that period, so this would make a loop.");
            }
        }

        return RulesResult.Ok(change);
    }

    /// <summary>Deletes a line that starts today or later (it has no history yet).</summary>
    public static RulesResult<ReportingLineChange> PlanDelete(ReportingLine line, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(line);

        return line.StartDate < today
            ? Fail("Only a reporting line that starts today or later can be deleted. End it instead to keep its history.")
            : RulesResult.Ok(new ReportingLineChange([], [line], null));
    }

    /// <summary>The lines as they would be after <paramref name="change"/>.</summary>
    public static IReadOnlyList<ReportingEdge> Apply(IEnumerable<ReportingLine> lines, ReportingLineChange change)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(change);

        var deleted = change.Deletes.Select(line => line.RowId).ToHashSet();
        var ends = change.Ends.ToDictionary(end => end.Line.RowId, end => end.EndDate);
        var edges = lines
            .Where(line => !deleted.Contains(line.RowId))
            .Select(line => ends.TryGetValue(line.RowId, out var end) ? ReportingEdge.From(line) with { EndDate = end } : ReportingEdge.From(line))
            .ToList();
        if (change.Add is { } add)
        {
            edges.Add(new ReportingEdge(add.SuperiorPositionId, add.SubordinatePositionId, add.StartDate, add.EndDate));
        }

        return edges;
    }

    /// <summary>
    /// True when, on some date in [start, end], <paramref name="superior"/> reports (directly or indirectly) to
    /// <paramref name="subordinate"/>. Checked on every date the hierarchy can change in that period.
    /// </summary>
    public static bool CreatesCycle(IReadOnlyList<ReportingEdge> edges, int superior, int subordinate, DateOnly start, DateOnly? end)
    {
        ArgumentNullException.ThrowIfNull(edges);

        if (superior == subordinate)
        {
            return true;
        }

        foreach (var date in ChangeDates(edges, start, end))
        {
            var visited = new HashSet<int>();
            var pending = new Stack<int>();
            pending.Push(superior);
            while (pending.Count > 0)
            {
                var position = pending.Pop();
                if (!visited.Add(position))
                {
                    continue;
                }

                foreach (var edge in edges.Where(edge => edge.SubordinatePositionId == position && edge.Covers(date)))
                {
                    if (edge.SuperiorPositionId == subordinate)
                    {
                        return true;
                    }

                    pending.Push(edge.SuperiorPositionId);
                }
            }
        }

        return false;
    }

    /// <summary>Subordinates with more than one superior on a date from <paramref name="from"/> on.</summary>
    public static IReadOnlyList<MultipleSuperiorsFinding> FindMultipleSuperiors(IEnumerable<ReportingEdge> edges, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(edges);

        var findings = new List<MultipleSuperiorsFinding>();
        foreach (var group in edges.Where(edge => edge.EndDate is null || edge.EndDate >= from).GroupBy(edge => edge.SubordinatePositionId))
        {
            var own = group.OrderBy(edge => edge.StartDate).ToList();
            for (var i = 0; i < own.Count; i++)
            {
                for (var j = i + 1; j < own.Count; j++)
                {
                    if (DatePeriod.Overlap(own[i].StartDate, own[i].EndDate, own[j].StartDate, own[j].EndDate))
                    {
                        var overlapFrom = own[j].StartDate > from ? own[j].StartDate : from;
                        findings.Add(new MultipleSuperiorsFinding(group.Key, own[i].SuperiorPositionId, own[j].SuperiorPositionId, overlapFrom));
                    }
                }
            }
        }

        return findings;
    }

    /// <summary>Loops in the hierarchy on any date from <paramref name="from"/> on; each loop is reported once.</summary>
    public static IReadOnlyList<CycleFinding> FindCycles(IReadOnlyList<ReportingEdge> edges, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(edges);

        var findings = new List<CycleFinding>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var date in ChangeDates(edges, from, null))
        {
            var parents = edges.Where(edge => edge.Covers(date)).ToLookup(edge => edge.SubordinatePositionId, edge => edge.SuperiorPositionId);
            foreach (var start in parents.Select(group => group.Key))
            {
                // Follow every path upwards; a position met again on the current path closes a loop.
                var path = new List<int>();
                Walk(start);

                void Walk(int position)
                {
                    var index = path.IndexOf(position);
                    if (index >= 0)
                    {
                        var loop = path.Skip(index).ToList();
                        var key = string.Join(',', loop.Order());
                        if (seen.Add(key))
                        {
                            findings.Add(new CycleFinding(loop, date));
                        }

                        return;
                    }

                    if (path.Count > 64)
                    {
                        return;
                    }

                    path.Add(position);
                    foreach (var parent in parents[position])
                    {
                        Walk(parent);
                    }

                    path.RemoveAt(path.Count - 1);
                }
            }
        }

        return findings;
    }

    /// <summary>The first date of the period and every later date in it on which some edge starts or stops.</summary>
    private static IEnumerable<DateOnly> ChangeDates(IEnumerable<ReportingEdge> edges, DateOnly start, DateOnly? end)
    {
        var dates = new SortedSet<DateOnly> { start };
        foreach (var edge in edges)
        {
            dates.Add(edge.StartDate);
            if (edge.EndDate is DateOnly last && last < DateOnly.MaxValue)
            {
                dates.Add(last.AddDays(1));
            }
        }

        return dates.Where(date => date >= start && (end is null || date <= end.Value));
    }

    private static RulesResult<ReportingLineChange> Fail(string error) => RulesResult.Fail<ReportingLineChange>(error);

    internal static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}

/// <summary>
/// Rules for the SHARED acting appointments. No backdating: starts and new ends are today or later. Appointments of one
/// position may not overlap. While one is active, the acting employee replaces the incumbent for Leave approvals.
/// History is kept: an appointment that started before today is only ended; one that starts today or later may be deleted.
/// </summary>
public static class ActingRules
{
    public static string? CheckAdd(IReadOnlyList<ActingAppointment> inPosition, DateOnly startDate, DateOnly? endDate, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(inPosition);

        if (startDate < today)
        {
            return "The start date cannot be before today.";
        }

        if (endDate is DateOnly end && end < startDate)
        {
            return "The end date cannot be before the start date.";
        }

        return Overlap(inPosition, null, startDate, endDate);
    }

    public static string? CheckEnd(IReadOnlyList<ActingAppointment> inPosition, ActingAppointment appointment, DateOnly? endDate, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(inPosition);
        ArgumentNullException.ThrowIfNull(appointment);

        if (appointment.EndDate is DateOnly currentEnd && currentEnd < today)
        {
            return "This acting appointment has already ended; its history cannot be changed.";
        }

        if (endDate is DateOnly end && end < today)
        {
            return "The end date cannot be before today.";
        }

        if (endDate is DateOnly last && last < appointment.StartDate)
        {
            return "The end date cannot be before the start date. To remove an appointment that has not started yet, delete it.";
        }

        if (endDate == appointment.EndDate)
        {
            return "The end date is unchanged.";
        }

        return Overlap(inPosition, appointment, appointment.StartDate, endDate);
    }

    public static string? CheckDelete(ActingAppointment appointment, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(appointment);

        return appointment.StartDate < today
            ? "Only an acting appointment that starts today or later can be deleted. End it instead to keep its history."
            : null;
    }

    /// <summary>Overlapping appointments of the same position that are current or future (from <paramref name="from"/>).</summary>
    public static IReadOnlyList<ActingOverlapFinding> FindOverlaps(IEnumerable<ActingAppointment> acting, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(acting);

        var findings = new List<ActingOverlapFinding>();
        foreach (var group in acting.Where(a => a.EndDate is null || a.EndDate >= from).GroupBy(a => a.PositionId))
        {
            var own = group.OrderBy(a => a.StartDate).ToList();
            for (var i = 0; i < own.Count; i++)
            {
                for (var j = i + 1; j < own.Count; j++)
                {
                    if (DatePeriod.Overlap(own[i].StartDate, own[i].EndDate, own[j].StartDate, own[j].EndDate))
                    {
                        findings.Add(new ActingOverlapFinding(group.Key, own[i], own[j]));
                    }
                }
            }
        }

        return findings;
    }

    private static string? Overlap(IEnumerable<ActingAppointment> inPosition, ActingAppointment? excluding, DateOnly startDate, DateOnly? endDate)
    {
        var clash = inPosition.FirstOrDefault(other => (excluding is null || other.RowId != excluding.RowId)
            && DatePeriod.Overlap(startDate, endDate, other.StartDate, other.EndDate));
        return clash is null
            ? null
            : $"{clash.EmployeeName} already acts in this position from {ReportingLineRules.Date(clash.StartDate)}" +
              (clash.EndDate is DateOnly end ? $" to {ReportingLineRules.Date(end)}" : " (open-ended)") +
              "; acting appointments of a position may not overlap.";
    }
}
