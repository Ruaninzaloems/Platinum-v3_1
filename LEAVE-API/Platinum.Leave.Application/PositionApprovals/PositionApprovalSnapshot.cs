using System.Globalization;
using Platinum.Leave.Domain.PositionApprovals;

namespace Platinum.Leave.Application.PositionApprovals;

/// <summary>Everything the Position Approval Setup page shows, read once per request.</summary>
public sealed record PositionApprovalSnapshot(
    DateOnly Today,
    SharedSchemaStatus Schema,
    IReadOnlyDictionary<int, PositionInfo> Positions,
    IReadOnlyDictionary<int, EmployeeInfo> Employees,
    SharedStructure Structure,
    IReadOnlyDictionary<int, PositionApprovalRole> Roles,
    int? MasterApproverPositionId,
    IReadOnlyList<PositionStructureChange> Changes)
{
    public string NameOf(int positionId) =>
        Positions.TryGetValue(positionId, out var position) ? position.Description : $"Position {positionId.ToString(CultureInfo.InvariantCulture)}";

    public string EmployeeNameOf(int employeeId) =>
        Employees.TryGetValue(employeeId, out var employee) ? employee.FullName : $"Employee {employeeId.ToString(CultureInfo.InvariantCulture)}";

    public IEnumerable<ActingAppointment> ActingIn(int positionId) => Structure.Acting.Where(a => a.PositionId == positionId);

    /// <summary>Who holds the position's authority on <paramref name="date"/>: an active acting employee replaces the incumbent.</summary>
    public PositionHolder HolderOf(int positionId, DateOnly date) =>
        PositionHolder.Resolve(Positions.GetValueOrDefault(positionId)?.IncumbentEmployeeId, ActingIn(positionId), date);

    public ApprovalAnchor? AnchorOf(int positionId) => Structure.Anchors.FirstOrDefault(a => a.PositionId == positionId);

    /// <summary>The line(s) of <paramref name="positionId"/> as subordinate in force on <paramref name="date"/>.</summary>
    public IReadOnlyList<ReportingLine> SuperiorLinesOn(int positionId, DateOnly date) =>
        [.. Structure.Lines.Where(line => line.SubordinatePositionId == positionId && line.Covers(date))];
}

public enum StructureIssueCode
{
    UnreadableSharedRow,
    MultipleSuperiors,
    ReportingCycle,
    InactivePositionInReportingLine,
    ActingInInactivePosition,
    OverlappingActing,
    ActingEmployeeNotEmployed,
    ActingEmployeeIsIncumbent,
    RoleOnInactivePosition,
    RoleOnVacantPosition,
    MasterApproverInactive,
    MasterApproverVacant,
    DateWithTimeOfDay,
    LeaveChangeNotPresent,
}

public enum IssueSeverity
{
    Error,
    Warning,
}

/// <summary>A configuration problem shown on the page. Leave reports these; it never corrects them itself.</summary>
/// <param name="PositionIds">The positions it concerns (the page shows it on each of them).</param>
public sealed record StructureIssue(StructureIssueCode Code, IssueSeverity Severity, IReadOnlyList<int> PositionIds, string Message);

/// <summary>Finds the configuration exceptions in current and future data (rows that ended before today are history).</summary>
public static class StructureIssueFinder
{
    public static IReadOnlyList<StructureIssue> Find(PositionApprovalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var today = snapshot.Today;
        var found = new List<StructureIssue>();
        void Add(StructureIssueCode code, IssueSeverity severity, string message, params int[] positions) =>
            found.Add(new StructureIssue(code, severity, positions.Distinct().ToList(), message));
        bool Current(DateOnly? end) => end is null || end >= today;
        string Name(int id) => snapshot.NameOf(id);
        bool Active(int id) => snapshot.Positions.TryGetValue(id, out var position) && position.IsActive;
        string Why(int id) => snapshot.Positions.ContainsKey(id) ? "is disabled or obsolete" : "does not exist";

        foreach (var row in snapshot.Structure.Unreadable)
        {
            Add(StructureIssueCode.UnreadableSharedRow, IssueSeverity.Error, row.Detail);
        }

        var lines = snapshot.Structure.Lines.Where(line => Current(line.EndDate)).ToList();
        var edges = lines.Select(ReportingEdge.From).ToList();
        foreach (var finding in ReportingLineRules.FindMultipleSuperiors(edges, today))
        {
            Add(StructureIssueCode.MultipleSuperiors, IssueSeverity.Error,
                $"{Name(finding.SubordinatePositionId)} reports to both {Name(finding.FirstSuperiorPositionId)} and " +
                $"{Name(finding.SecondSuperiorPositionId)} from {Date(finding.From)}. End or delete one of the lines.",
                finding.SubordinatePositionId, finding.FirstSuperiorPositionId, finding.SecondSuperiorPositionId);
        }

        foreach (var cycle in ReportingLineRules.FindCycles(edges, today))
        {
            Add(StructureIssueCode.ReportingCycle, IssueSeverity.Error,
                $"{string.Join(" → ", cycle.PositionIds.Select(Name))} report to each other in a loop on {Date(cycle.On)}.",
                [.. cycle.PositionIds]);
        }

        foreach (var line in lines)
        {
            foreach (var id in new[] { line.SuperiorPositionId, line.SubordinatePositionId }.Where(id => !Active(id)))
            {
                Add(StructureIssueCode.InactivePositionInReportingLine, IssueSeverity.Error,
                    $"{Name(line.SubordinatePositionId)} reports to {Name(line.SuperiorPositionId)} from {Date(line.StartDate)}, " +
                    $"but {Name(id)} {Why(id)}.",
                    line.SuperiorPositionId, line.SubordinatePositionId);
            }
        }

        var acting = snapshot.Structure.Acting.Where(a => Current(a.EndDate)).ToList();
        foreach (var overlap in ActingRules.FindOverlaps(acting, today))
        {
            Add(StructureIssueCode.OverlappingActing, IssueSeverity.Error,
                $"{overlap.First.EmployeeName} and {overlap.Second.EmployeeName} both act in {Name(overlap.PositionId)} from " +
                $"{Date(overlap.Second.StartDate)}. While they overlap the position has no authorised holder. End or delete one.",
                overlap.PositionId);
        }

        foreach (var appointment in acting)
        {
            if (!Active(appointment.PositionId))
            {
                Add(StructureIssueCode.ActingInInactivePosition, IssueSeverity.Error,
                    $"{appointment.EmployeeName} acts in {Name(appointment.PositionId)}, which {Why(appointment.PositionId)}.",
                    appointment.PositionId);
            }

            var from = appointment.StartDate > today ? appointment.StartDate : today;
            if (!snapshot.Employees.TryGetValue(appointment.EmployeeId, out var employee) || !employee.IsEmployedOn(from))
            {
                Add(StructureIssueCode.ActingEmployeeNotEmployed, IssueSeverity.Error,
                    $"{appointment.EmployeeName} (employee {appointment.EmployeeId.ToString(CultureInfo.InvariantCulture)}) acts in " +
                    $"{Name(appointment.PositionId)} but is not employed on {Date(from)}.",
                    appointment.PositionId);
            }

            if (snapshot.Positions.GetValueOrDefault(appointment.PositionId)?.IncumbentEmployeeId == appointment.EmployeeId)
            {
                Add(StructureIssueCode.ActingEmployeeIsIncumbent, IssueSeverity.Warning,
                    $"{appointment.EmployeeName} acts in {Name(appointment.PositionId)}, which they already hold permanently.",
                    appointment.PositionId);
            }
        }

        foreach (var role in snapshot.Roles.Values.Where(role => role.IsRecommender || role.IsApprover))
        {
            var roles = RoleNames(role);
            if (!Active(role.PositionId))
            {
                Add(StructureIssueCode.RoleOnInactivePosition, IssueSeverity.Error,
                    $"{Name(role.PositionId)} is {roles} but {Why(role.PositionId)}.", role.PositionId);
            }
            else if (snapshot.HolderOf(role.PositionId, today).IsVacant)
            {
                Add(StructureIssueCode.RoleOnVacantPosition, IssueSeverity.Warning,
                    $"{Name(role.PositionId)} is {roles} but is vacant with no acting appointment, so nobody holds its authority today.",
                    role.PositionId);
            }
        }

        if (snapshot.MasterApproverPositionId is int master)
        {
            if (!Active(master))
            {
                Add(StructureIssueCode.MasterApproverInactive, IssueSeverity.Error,
                    $"The Leave Master Approver position {Name(master)} {Why(master)}. Choose another on Leave Setup.", master);
            }
            else if (snapshot.HolderOf(master, today).IsVacant)
            {
                Add(StructureIssueCode.MasterApproverVacant, IssueSeverity.Warning,
                    $"The Leave Master Approver position {Name(master)} is vacant with no acting appointment.", master);
            }
        }

        foreach (var line in lines.Where(line => line.HasTimeOfDay))
        {
            Add(StructureIssueCode.DateWithTimeOfDay, IssueSeverity.Warning,
                $"The reporting line of {Name(line.SubordinatePositionId)} to {Name(line.SuperiorPositionId)} has a stored date with a time of day " +
                $"(start {line.StoredStartDate.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}). It may have been entered elsewhere " +
                "and be a day out. Check its dates.",
                line.SuperiorPositionId, line.SubordinatePositionId);
        }

        foreach (var appointment in acting.Where(a => a.HasTimeOfDay))
        {
            Add(StructureIssueCode.DateWithTimeOfDay, IssueSeverity.Warning,
                $"The acting appointment of {appointment.EmployeeName} in {Name(appointment.PositionId)} has a stored date with a time of day " +
                $"(start {appointment.StoredStartDate.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}). It may have been entered " +
                "elsewhere and be a day out. Check its dates.",
                appointment.PositionId);
        }

        found.AddRange(FindLostChanges(snapshot));
        return found;
    }

    /// <summary>
    /// Leave changes whose result is no longer in the shared tables: most likely an Overtime save of a position page
    /// opened before the Leave change, which re-writes all of that position's rows.
    /// </summary>
    private static IEnumerable<StructureIssue> FindLostChanges(PositionApprovalSnapshot snapshot)
    {
        var latest = snapshot.Changes
            .Where(change => change.ItemKind != StructureItemKind.Anchor && change.StartDate is not null)
            .GroupBy(change => (change.ItemKind, change.PositionId, change.SubordinatePositionId, change.ActingEmployeeId, change.StartDate))
            .Select(group => group.OrderBy(change => change.Id).Last());

        foreach (var change in latest)
        {
            var start = change.StartDate!.Value;
            var isLine = change.ItemKind == StructureItemKind.ReportingLine;
            var rows = isLine
                ? snapshot.Structure.Lines
                    .Where(l => l.SuperiorPositionId == change.PositionId && l.SubordinatePositionId == change.SubordinatePositionId && l.StartDate == start)
                    .Select(l => (Present: true, l.EndDate)).ToList()
                : snapshot.Structure.Acting
                    .Where(a => a.PositionId == change.PositionId && a.EmployeeId == change.ActingEmployeeId && a.StartDate == start)
                    .Select(a => (Present: true, a.EndDate)).ToList();

            var expectedPresent = change.ChangeType != StructureChangeType.Deleted;
            var matches = expectedPresent ? rows.Any(row => row.EndDate == change.EndDate) : rows.Count == 0;
            if (matches)
            {
                continue;
            }

            var what = isLine
                ? $"The reporting line of {snapshot.NameOf(change.SubordinatePositionId!.Value)} to {snapshot.NameOf(change.PositionId)} from {Date(start)}"
                : $"The acting appointment of {snapshot.EmployeeNameOf(change.ActingEmployeeId!.Value)} in {snapshot.NameOf(change.PositionId)} from {Date(start)}";
            var message = expectedPresent
                ? $"{what} saved in Leave on {change.ChangedDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} is no longer as Leave saved it. " +
                  "It was probably changed or overwritten outside Leave. Check it and re-enter it if needed."
                : $"{what}, deleted in Leave on {change.ChangedDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}, exists again. " +
                  "It was probably re-entered outside Leave. Check it.";
            int[] positions = isLine ? [change.PositionId, change.SubordinatePositionId!.Value] : [change.PositionId];
            yield return new StructureIssue(StructureIssueCode.LeaveChangeNotPresent, IssueSeverity.Warning, positions, message);
        }
    }

    private static string RoleNames(PositionApprovalRole role) => (role.IsRecommender, role.IsApprover) switch
    {
        (true, true) => "a Leave Recommender and Leave Approver",
        (true, false) => "a Leave Recommender",
        _ => "a Leave Approver",
    };

    private static string Date(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
