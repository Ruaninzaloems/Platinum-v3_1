namespace Platinum.Leave.Domain.PositionApprovals;

// The reporting lines and acting appointments Leave SHARES with Overtime (dbo.Payroll_PositionReportingRelationship and
// dbo.Payroll_TemporaryActingAppointment, both hanging off a dbo.Payroll_PositionApprovalConfig "anchor" row of the
// superior or acted-into position). Overtime owns their schema, re-creates a position's rows (new Ids) whenever it saves
// that position and keeps no history, so Leave identifies a row by natural key and checks the values it read before it
// changes anything.

/// <summary>Kind of shared row (dbo.Leave_PositionStructureChange.ItemKind).</summary>
public enum StructureItemKind : byte
{
    /// <summary>A dbo.Payroll_PositionApprovalConfig row Leave created (Overtime flags all off).</summary>
    Anchor = 1,

    ReportingLine = 2,

    ActingAppointment = 3,
}

/// <summary>dbo.Leave_PositionStructureChange.ChangeType.</summary>
public enum StructureChangeType : byte
{
    Added = 1,

    /// <summary>Ended, or the end of a current or future row moved.</summary>
    EndDateChanged = 2,

    /// <summary>Only a row whose start date is today or later (same-day corrections and rows not yet in effect).</summary>
    Deleted = 3,
}

/// <summary>Whole-day, inclusive periods; a null end is open-ended.</summary>
public static class DatePeriod
{
    public static bool Covers(DateOnly start, DateOnly? end, DateOnly date) => start <= date && (end is null || date <= end.Value);

    public static bool Overlap(DateOnly aStart, DateOnly? aEnd, DateOnly bStart, DateOnly? bEnd) =>
        (bEnd is null || aStart <= bEnd.Value) && (aEnd is null || bStart <= aEnd.Value);
}

/// <summary>How dates are read from and written to the shared datetime2 columns.</summary>
public static class SharedDates
{
    /// <summary>Open-ended in the shared acting table, whose EndDate is NOT NULL (Overtime's convention).</summary>
    public static readonly DateOnly OpenEnd = new(9999, 12, 31);

    /// <summary>
    /// The calendar date of a stored value. Leave writes midnight. A value with a time of day (Overtime's page may store
    /// local midnight as UTC, e.g. 22:00 the day before) is read by its date part as stored, never adjusted, and is
    /// reported as a configuration exception.
    /// </summary>
    public static DateOnly ToDate(DateTime stored) => DateOnly.FromDateTime(stored);

    /// <summary>Null (or any value in year 9999) means open-ended.</summary>
    public static DateOnly? ToEndDate(DateTime? stored) =>
        stored is not DateTime value || value.Year == OpenEnd.Year ? null : DateOnly.FromDateTime(value);

    public static bool HasTimeOfDay(DateTime stored) => stored.Year != OpenEnd.Year && stored.TimeOfDay != TimeSpan.Zero;

    public static DateTime ToStored(DateOnly date) => date.ToDateTime(TimeOnly.MinValue);
}

/// <summary>A row of dbo.Payroll_PositionApprovalConfig with a numeric position (Overtime's flags are read only).</summary>
public sealed record ApprovalAnchor(
    Guid Id,
    int PositionId,
    bool IsOvertimeRecommender,
    bool IsOvertimeApprover,
    bool IsOvertimeExcessApprover);

/// <summary>
/// A reporting line: <see cref="SubordinatePositionId"/> reports to <see cref="SuperiorPositionId"/> (the anchor's
/// position; the shared column ReportsToPositionId holds the SUBORDINATE). The stored values are kept so a change only
/// applies while the row is still exactly as it was read.
/// </summary>
public sealed record ReportingLine(
    Guid RowId,
    Guid AnchorId,
    int SuperiorPositionId,
    int SubordinatePositionId,
    DateOnly StartDate,
    DateOnly? EndDate,
    DateTime StoredStartDate,
    DateTime? StoredEndDate)
{
    public bool Covers(DateOnly date) => DatePeriod.Covers(StartDate, EndDate, date);

    public bool HasTimeOfDay =>
        SharedDates.HasTimeOfDay(StoredStartDate) || (StoredEndDate is DateTime end && SharedDates.HasTimeOfDay(end));
}

/// <summary>An acting appointment: <see cref="EmployeeId"/> acts in <see cref="PositionId"/> (the anchor's position).</summary>
public sealed record ActingAppointment(
    Guid RowId,
    Guid AnchorId,
    int PositionId,
    int EmployeeId,
    string EmployeeName,
    DateOnly StartDate,
    DateOnly? EndDate,
    DateTime StoredStartDate,
    DateTime StoredEndDate)
{
    public bool Covers(DateOnly date) => DatePeriod.Covers(StartDate, EndDate, date);

    public bool HasTimeOfDay => SharedDates.HasTimeOfDay(StoredStartDate) || SharedDates.HasTimeOfDay(StoredEndDate);
}

/// <summary>A shared row Leave cannot interpret (e.g. a non-numeric position or employee id); reported, never changed.</summary>
public sealed record UnreadableSharedRow(StructureItemKind Kind, Guid RowId, string Detail);

/// <summary>Everything in the three shared tables, as read.</summary>
public sealed record SharedStructure(
    IReadOnlyList<ApprovalAnchor> Anchors,
    IReadOnlyList<ReportingLine> Lines,
    IReadOnlyList<ActingAppointment> Acting,
    IReadOnlyList<UnreadableSharedRow> Unreadable)
{
    public static SharedStructure Empty { get; } = new([], [], [], []);
}

/// <summary>Who holds a position's authority on a date: an active acting employee replaces the incumbent.</summary>
/// <param name="IsAmbiguous">More than one acting appointment is active (invalid data): nobody is treated as the holder.</param>
public sealed record PositionHolder(int? EmployeeId, bool IsActing, bool IsAmbiguous)
{
    public bool IsVacant => EmployeeId is null && !IsAmbiguous;

    /// <param name="incumbentEmployeeId">dbo.Payroll_Position.EmployeeID (0 or null = vacant).</param>
    public static PositionHolder Resolve(int? incumbentEmployeeId, IEnumerable<ActingAppointment> actingInPosition, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(actingInPosition);

        var active = actingInPosition.Where(a => a.Covers(date)).ToList();
        return active.Count switch
        {
            > 1 => new PositionHolder(null, false, true),
            1 => new PositionHolder(active[0].EmployeeId, true, false),
            _ => new PositionHolder(incumbentEmployeeId is > 0 ? incumbentEmployeeId : null, false, false),
        };
    }
}
