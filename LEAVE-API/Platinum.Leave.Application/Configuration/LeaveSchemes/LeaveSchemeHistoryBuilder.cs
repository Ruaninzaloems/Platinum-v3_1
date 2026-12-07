using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.LeaveSchemes;
using static Platinum.Leave.Application.Configuration.LeaveTypes.LeaveTypeLabels;

namespace Platinum.Leave.Application.Configuration.LeaveSchemes;

/// <summary>
/// One entry of the scheme History panel. <see cref="Source"/> is "Scheme" for header changes or "LeaveType" for a
/// Leave Type added, changed or removed; <see cref="Key"/> is unique across both.
/// </summary>
public sealed record SchemeHistoryEntry(
    string Key,
    string Source,
    string ChangeType,
    DateOnly EffectiveDate,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate,
    int? LeaveTypeId,
    string? LeaveType,
    IReadOnlyList<HistoryFieldChange> Changes);

/// <summary>Merges header and link snapshots into one timeline (most recent first), diffing each against its predecessor.</summary>
public static class LeaveSchemeHistoryBuilder
{
    public static IReadOnlyList<SchemeHistoryEntry> Build(
        IEnumerable<LeaveSchemeHistory> headerSnapshots,
        IEnumerable<LeaveSchemeLeaveTypeHistory> linkSnapshots,
        IReadOnlySet<int> existingLinkIds,
        IReadOnlyDictionary<int, string> leaveTypeNames,
        IReadOnlyDictionary<int, string> conditionOfServiceNames,
        IReadOnlyDictionary<int, string> userNames)
    {
        ArgumentNullException.ThrowIfNull(headerSnapshots);
        ArgumentNullException.ThrowIfNull(linkSnapshots);
        ArgumentNullException.ThrowIfNull(existingLinkIds);
        ArgumentNullException.ThrowIfNull(conditionOfServiceNames);

        string Condition(int id) => conditionOfServiceNames.GetValueOrDefault(id) ?? Number(id);

        var entries = new List<SchemeHistoryEntry>();

        LeaveSchemeHistory? previousHeader = null;
        foreach (var snapshot in headerSnapshots.OrderBy(s => s.ChangedDate).ThenBy(s => s.Id))
        {
            var changes = new List<HistoryFieldChange>();
            Add(changes, "Description", previousHeader?.Description, snapshot.Description, previousHeader is null);
            Add(changes, "Condition of Service", previousHeader is null ? null : Condition(previousHeader.ConditionOfServiceId), Condition(snapshot.ConditionOfServiceId), previousHeader is null);
            Add(changes, "Start Date", previousHeader is null ? null : Date(previousHeader.StartDate), Date(snapshot.StartDate), previousHeader is null);
            Add(changes, "End Date", previousHeader is null ? null : EndDate(previousHeader.EndDate), EndDate(snapshot.EndDate), previousHeader is null);
            entries.Add(new SchemeHistoryEntry(
                $"S{snapshot.Id}",
                "Scheme",
                snapshot.ChangeType.ToString(),
                snapshot.EffectiveDate,
                snapshot.ChangedBy,
                userNames.GetValueOrDefault(snapshot.ChangedBy),
                snapshot.ChangedDate,
                null,
                null,
                changes));
            previousHeader = snapshot;
        }

        foreach (var link in linkSnapshots.GroupBy(s => s.LeaveSchemeLeaveTypeId))
        {
            LeaveSchemeLeaveTypeHistory? previous = null;
            foreach (var snapshot in link.OrderBy(s => s.ChangedDate).ThenBy(s => s.Id))
            {
                var changes = new List<HistoryFieldChange>();
                var deleted = snapshot.ChangeType == SchemeLinkChangeType.Removed && !existingLinkIds.Contains(snapshot.LeaveSchemeLeaveTypeId);
                if (deleted)
                {
                    changes.Add(new("Status", $"Scheduled {Period(snapshot.StartDate, snapshot.EndDate)}", "Deleted before it took effect"));
                }
                else
                {
                    var first = previous is null;
                    Add(changes, "Start Date", first ? null : Date(previous!.StartDate), Date(snapshot.StartDate), first);
                    Add(changes, "End Date", first ? null : EndDate(previous!.EndDate), EndDate(snapshot.EndDate), first);
                }

                entries.Add(new SchemeHistoryEntry(
                    $"L{snapshot.Id}",
                    "LeaveType",
                    snapshot.ChangeType.ToString(),
                    snapshot.EffectiveDate,
                    snapshot.ChangedBy,
                    userNames.GetValueOrDefault(snapshot.ChangedBy),
                    snapshot.ChangedDate,
                    snapshot.LeaveTypeId,
                    leaveTypeNames.GetValueOrDefault(snapshot.LeaveTypeId) ?? $"Leave Type {snapshot.LeaveTypeId}",
                    changes));
                previous = snapshot;
            }
        }

        // Within one save the header entry is listed before its link entries.
        return [.. entries
            .OrderByDescending(e => e.ChangedDate)
            .ThenBy(e => e.Source == "Scheme" ? 0 : 1)
            .ThenByDescending(e => long.Parse(e.Key[1..], System.Globalization.CultureInfo.InvariantCulture))];
    }

    private static void Add(List<HistoryFieldChange> changes, string field, string? before, string now, bool first)
    {
        if (first || !string.Equals(before, now, StringComparison.Ordinal))
        {
            changes.Add(new HistoryFieldChange(field, first ? null : before, now));
        }
    }

    private static string Period(DateOnly start, DateOnly end) =>
        end == Domain.Configuration.LeaveTypes.ValueRules.OpenEndDate ? $"from {Date(start)}" : $"{Date(start)} – {Date(end)}";
}
