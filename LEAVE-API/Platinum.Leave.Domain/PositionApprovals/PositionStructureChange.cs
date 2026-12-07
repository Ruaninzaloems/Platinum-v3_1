namespace Platinum.Leave.Domain.PositionApprovals;

/// <summary>
/// dbo.Leave_PositionStructureChange: one change Leave made to a shared row. Rows are identified by natural key
/// (position, subordinate or acting employee, start date), never by the shared row Id, which Overtime re-creates.
/// All rows of one save share <see cref="ChangeSetId"/> (e.g. a same-day correction: Deleted + Added).
/// </summary>
public sealed class PositionStructureChange
{
    private PositionStructureChange()
    {
    }

    public long Id { get; private set; }

    public Guid ChangeSetId { get; private set; }

    public StructureItemKind ItemKind { get; private set; }

    public StructureChangeType ChangeType { get; private set; }

    /// <summary>Superior (reporting line), acted-into position (acting) or the anchor's position.</summary>
    public int PositionId { get; private set; }

    public int? SubordinatePositionId { get; private set; }

    public int? ActingEmployeeId { get; private set; }

    /// <summary>Null only for an anchor.</summary>
    public DateOnly? StartDate { get; private set; }

    /// <summary>The end before the change (EndDateChanged only).</summary>
    public DateOnly? PreviousEndDate { get; private set; }

    /// <summary>The end after the change; for Deleted, the deleted row's end. Null = open-ended.</summary>
    public DateOnly? EndDate { get; private set; }

    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static PositionStructureChange AnchorCreated(Guid changeSetId, int positionId, int changedBy, DateTime utcNow) => new()
    {
        ChangeSetId = changeSetId,
        ItemKind = StructureItemKind.Anchor,
        ChangeType = StructureChangeType.Added,
        PositionId = positionId,
        ChangedBy = changedBy,
        ChangedDate = utcNow,
    };

    public static PositionStructureChange ReportingLine(
        Guid changeSetId,
        StructureChangeType changeType,
        int superiorPositionId,
        int subordinatePositionId,
        DateOnly startDate,
        DateOnly? endDate,
        DateOnly? previousEndDate,
        int changedBy,
        DateTime utcNow) => new()
        {
            ChangeSetId = changeSetId,
            ItemKind = StructureItemKind.ReportingLine,
            ChangeType = changeType,
            PositionId = superiorPositionId,
            SubordinatePositionId = subordinatePositionId,
            StartDate = startDate,
            EndDate = endDate,
            PreviousEndDate = changeType == StructureChangeType.EndDateChanged ? previousEndDate : null,
            ChangedBy = changedBy,
            ChangedDate = utcNow,
        };

    public static PositionStructureChange Acting(
        Guid changeSetId,
        StructureChangeType changeType,
        int positionId,
        int employeeId,
        DateOnly startDate,
        DateOnly? endDate,
        DateOnly? previousEndDate,
        int changedBy,
        DateTime utcNow) => new()
        {
            ChangeSetId = changeSetId,
            ItemKind = StructureItemKind.ActingAppointment,
            ChangeType = changeType,
            PositionId = positionId,
            ActingEmployeeId = employeeId,
            StartDate = startDate,
            EndDate = endDate,
            PreviousEndDate = changeType == StructureChangeType.EndDateChanged ? previousEndDate : null,
            ChangedBy = changedBy,
            ChangedDate = utcNow,
        };
}
