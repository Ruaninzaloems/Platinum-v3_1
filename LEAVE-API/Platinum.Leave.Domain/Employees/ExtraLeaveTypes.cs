using Platinum.Leave.Domain.Configuration;

namespace Platinum.Leave.Domain.Employees;

/// <summary>User-entered values of an additional Leave Type. A null EndDate means open-ended.</summary>
public sealed record ExtraLeaveTypeDetails(int? LeaveTypeId, DateOnly? StartDate, DateOnly? EndDate, string? Reason)
{
    public DateOnly End => EndDate ?? AssignmentDetails.OpenEnd;

    public string? TrimmedReason => string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim();

    /// <summary>Checks the values on their own; employee, coverage and duplicate checks are made by the service.</summary>
    public IReadOnlyList<FieldError> Validate()
    {
        var errors = new List<FieldError>();
        if (LeaveTypeId is null)
        {
            errors.Add(new(nameof(LeaveTypeId), "Select a Leave Type."));
        }

        if (StartDate is not DateOnly start)
        {
            errors.Add(new(nameof(StartDate), "Start Date is required."));
        }
        else if (EndDate is DateOnly end && end < start)
        {
            errors.Add(new(nameof(EndDate), "End Date cannot be before Start Date."));
        }

        if (TrimmedReason is null)
        {
            errors.Add(new(nameof(Reason), "A reason is required for an additional Leave Type."));
        }
        else if (TrimmedReason.Length > AssignmentDetails.ReasonMaxLength)
        {
            errors.Add(new(nameof(Reason), "Reason cannot be longer than 500 characters."));
        }

        return errors;
    }
}

/// <summary>Kind of row in dbo.Leave_EmployeeLeaveTypeHistory; values match its CHECK constraint (1-5).</summary>
public enum ExtraChangeType : byte
{
    Created = 1,

    /// <summary>Dates, reason or status changed (including a reinstatement after scheme coverage was removed).</summary>
    Updated = 2,

    /// <summary>Only the end date moved earlier.</summary>
    Ended = 3,
    Cancelled = 4,

    /// <summary>The employee's scheme now provides this Leave Type for the segment.</summary>
    Superseded = 5,
}

/// <summary>Snapshot of an additional Leave Type row after a change (dbo.Leave_EmployeeLeaveTypeHistory).</summary>
public sealed class EmployeeExtraLeaveTypeHistory
{
    private EmployeeExtraLeaveTypeHistory()
    {
    }

    public long Id { get; private set; }

    public int EmployeeLeaveTypeId { get; private set; }

    public int EmployeeId { get; private set; }

    public ExtraChangeType ChangeType { get; private set; }

    public DateOnly EffectiveDate { get; private set; }

    public int LeaveTypeId { get; private set; }

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public AssignmentStatus Status { get; private set; }

    public int? SupersededBySchemeLinkId { get; private set; }

    public int? SplitFromId { get; private set; }

    /// <summary>Why the change was made (corrections, cancellations, scheme-driven splits and their resolution).</summary>
    public string? ChangeReason { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static EmployeeExtraLeaveTypeHistory Capture(
        EmployeeExtraLeaveType extra,
        ExtraChangeType changeType,
        DateOnly effectiveDate,
        string? changeReason,
        int changedBy,
        DateTime changedDate)
    {
        ArgumentNullException.ThrowIfNull(extra);
        if (extra.Id <= 0)
        {
            throw new InvalidOperationException("Save the additional Leave Type before recording its history.");
        }

        return new EmployeeExtraLeaveTypeHistory
        {
            EmployeeLeaveTypeId = extra.Id,
            EmployeeId = extra.EmployeeId,
            ChangeType = changeType,
            EffectiveDate = effectiveDate,
            LeaveTypeId = extra.LeaveTypeId,
            StartDate = extra.StartDate,
            EndDate = extra.EndDate,
            Reason = extra.Reason,
            Status = extra.Status,
            SupersededBySchemeLinkId = extra.SupersededBySchemeLinkId,
            SplitFromId = extra.SplitFromId,
            ChangeReason = changeReason,
            ChangedBy = changedBy,
            ChangedDate = changedDate,
        };
    }
}

/// <summary>
/// The scheme link that provides a Leave Type on some dates. <see cref="LinkId"/> is 0 for a link added in an unsaved
/// scheme edit; <see cref="Key"/> identifies it independently of its (not yet assigned) Id.
/// </summary>
public sealed record SchemeProvider(int SchemeId, string SchemeDescription, int LinkId, DateOnly LinkStartDate)
{
    public string Key => $"{SchemeId.ToString(System.Globalization.CultureInfo.InvariantCulture)}@{LinkStartDate:yyyyMMdd}";
}

/// <summary>A run of dates that is either provided by one scheme link or not provided by the scheme at all.</summary>
public sealed record ProvisionSegment(DateOnly StartDate, DateOnly EndDate, SchemeProvider? Provider);

/// <summary>How a Superseded segment that lost its scheme coverage is resolved; chosen explicitly by the user.</summary>
public enum ExtraResolution
{
    /// <summary>The additional Leave Type applies again (Active) for the dates the scheme no longer provides.</summary>
    Reinstate = 1,

    /// <summary>The entitlement ends for those dates (Cancelled, kept with history).</summary>
    Cancel = 2,
}

/// <summary>One planned segment of an additional Leave Type row.</summary>
/// <param name="CoverageLost">A Superseded segment the scheme no longer provides and that has no resolution yet.</param>
/// <param name="Resolved">The resolution applied to a lost-coverage segment, when one was chosen.</param>
public sealed record PlannedSegment(
    DateOnly StartDate,
    DateOnly EndDate,
    AssignmentStatus Status,
    SchemeProvider? Provider,
    bool CoverageLost = false,
    ExtraResolution? Resolved = null)
{
    /// <summary>The link Id stored on a Superseded row (null otherwise, or 0 for a link not saved yet).</summary>
    public int? SupersededByLinkId => Status == AssignmentStatus.Superseded ? Provider?.LinkId : null;
}

/// <summary>The planned segments for one row (an existing row, or a new one when <see cref="Row"/> is null).</summary>
public sealed record ExtraRowPlan(EmployeeExtraLeaveType? Row, int LeaveTypeId, IReadOnlyList<PlannedSegment> Segments)
{
    /// <summary>True when an existing row is split, re-statused or re-pointed (a new row always changes).</summary>
    public bool Changes => Row is null
        || Segments.Count != 1
        || !Row.Matches(Segments[0], null)
        || (Segments[0].Provider is { LinkId: 0 });

    public bool HasUnresolvedLoss => Segments.Any(s => s.CoverageLost);
}

/// <summary>
/// Scheme coverage of additional Leave Types (U3). A Leave Type is provided by the scheme on a date when an Active
/// scheme assignment covers it and that scheme has a link for the type on that date (assignment ∩ link ∩ extra).
/// Only the actually provided dates of an Active extra become Superseded; the dates before and after stay Active. A
/// Superseded segment that loses its coverage is never restored or dropped silently: it needs an explicit resolution.
/// </summary>
public static class ExtraCoverage
{
    /// <summary>Splits [<paramref name="start"/>, <paramref name="end"/>] into provided and not-provided runs.</summary>
    public static IReadOnlyList<ProvisionSegment> Segments(
        int leaveTypeId,
        DateOnly start,
        DateOnly end,
        IEnumerable<EmployeeLeaveAssignment> assignments,
        IReadOnlyDictionary<int, SchemeFacts> schemes)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(schemes);

        var provided = new List<(DateOnly From, DateOnly To, SchemeProvider Provider)>();
        foreach (var assignment in assignments.Where(a => a.Status == AssignmentStatus.Active && a.AssignmentType == AssignmentType.Scheme))
        {
            if (assignment.LeaveSchemeId is not int schemeId || !schemes.TryGetValue(schemeId, out var scheme))
            {
                continue;
            }

            foreach (var link in scheme.Links.Where(l => l.LeaveTypeId == leaveTypeId))
            {
                var from = Max(Max(assignment.StartDate, link.StartDate), start);
                var to = Min(Min(assignment.EndDate, link.EndDate), end);
                if (from <= to)
                {
                    provided.Add((from, to, new SchemeProvider(scheme.Id, scheme.Description, link.Id, link.StartDate)));
                }
            }
        }

        var segments = new List<ProvisionSegment>();
        var cursor = start;
        foreach (var (from, to, provider) in provided.OrderBy(p => p.From))
        {
            if (to < cursor)
            {
                continue;
            }

            var clippedFrom = Max(from, cursor);
            if (clippedFrom > cursor)
            {
                Append(segments, new ProvisionSegment(cursor, clippedFrom.AddDays(-1), null));
            }

            Append(segments, new ProvisionSegment(clippedFrom, to, provider));
            if (to >= end)
            {
                return segments;
            }

            cursor = to.AddDays(1);
        }

        Append(segments, new ProvisionSegment(cursor, end, null));
        return segments;
    }

    /// <summary>
    /// Plans one row over its period. Active rows: provided runs become Superseded, the rest stays Active. Superseded
    /// rows: still-provided runs stay Superseded (re-pointed when another link now provides them); runs no longer
    /// provided take <paramref name="resolution"/>, or are marked <see cref="PlannedSegment.CoverageLost"/> without one.
    /// </summary>
    public static ExtraRowPlan PlanRow(
        EmployeeExtraLeaveType? row,
        int leaveTypeId,
        AssignmentStatus status,
        IReadOnlyList<ProvisionSegment> provision,
        ExtraResolution? resolution)
    {
        ArgumentNullException.ThrowIfNull(provision);
        var planned = new List<PlannedSegment>();
        foreach (var segment in provision)
        {
            PlannedSegment next;
            if (segment.Provider is { } provider)
            {
                next = new PlannedSegment(segment.StartDate, segment.EndDate, AssignmentStatus.Superseded, provider);
            }
            else if (status == AssignmentStatus.Superseded)
            {
                next = resolution switch
                {
                    ExtraResolution.Reinstate => new PlannedSegment(segment.StartDate, segment.EndDate, AssignmentStatus.Active, null, Resolved: ExtraResolution.Reinstate),
                    ExtraResolution.Cancel => new PlannedSegment(segment.StartDate, segment.EndDate, AssignmentStatus.Cancelled, null, Resolved: ExtraResolution.Cancel),
                    _ => new PlannedSegment(segment.StartDate, segment.EndDate, AssignmentStatus.Superseded, null, CoverageLost: true),
                };
            }
            else
            {
                next = new PlannedSegment(segment.StartDate, segment.EndDate, AssignmentStatus.Active, null);
            }

            // Adjacent runs with the same outcome (e.g. two links of the same scheme back to back) stay one segment.
            if (planned.Count > 0 && SameOutcome(planned[^1], next) && planned[^1].EndDate.AddDays(1) == next.StartDate)
            {
                planned[^1] = planned[^1] with { EndDate = next.EndDate };
            }
            else
            {
                planned.Add(next);
            }
        }

        return new ExtraRowPlan(row, leaveTypeId, planned);
    }

    /// <summary>The first date of the period not covered by an Active scheme assignment, or null when fully covered.</summary>
    public static DateOnly? FirstDateWithoutSchemeAssignment(DateOnly start, DateOnly end, IEnumerable<EmployeeLeaveAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var cursor = start;
        foreach (var a in assignments
            .Where(a => a.Status == AssignmentStatus.Active && a.AssignmentType == AssignmentType.Scheme)
            .OrderBy(a => a.StartDate))
        {
            if (a.StartDate > cursor)
            {
                break;
            }

            if (a.EndDate >= cursor)
            {
                if (a.EndDate >= end)
                {
                    return null;
                }

                cursor = a.EndDate.AddDays(1);
            }
        }

        return cursor;
    }

    private static bool SameOutcome(PlannedSegment a, PlannedSegment b) =>
        a.Status == b.Status && a.CoverageLost == b.CoverageLost && a.Resolved == b.Resolved && a.Provider?.Key == b.Provider?.Key
        && a.Provider?.LinkId == b.Provider?.LinkId;

    private static void Append(List<ProvisionSegment> segments, ProvisionSegment next)
    {
        if (segments.Count > 0 && segments[^1].Provider == next.Provider && segments[^1].EndDate.AddDays(1) == next.StartDate)
        {
            segments[^1] = segments[^1] with { EndDate = next.EndDate };
            return;
        }

        segments.Add(next);
    }

    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
