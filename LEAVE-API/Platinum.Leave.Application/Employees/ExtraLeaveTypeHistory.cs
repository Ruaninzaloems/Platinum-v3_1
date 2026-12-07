using System.Globalization;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Employees;

namespace Platinum.Leave.Application.Employees;

/// <summary>One entry of the employee's additional Leave Type history, most recent first.</summary>
/// <param name="Subject">e.g. "Long Service Leave (additional)".</param>
public sealed record ExtraLeaveTypeHistoryEntry(
    long Id,
    int ExtraId,
    string Subject,
    ExtraChangeType ChangeType,
    DateOnly EffectiveDate,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate,
    string? ChangeReason,
    IReadOnlyList<HistoryFieldChange> Changes);

public static class ExtraLeaveTypeHistoryBuilder
{
    public static IReadOnlyList<ExtraLeaveTypeHistoryEntry> Build(
        IEnumerable<EmployeeExtraLeaveTypeHistory> snapshots,
        IReadOnlyDictionary<int, string> leaveTypeNames,
        IReadOnlyDictionary<int, string> linkSchemeNames,
        IReadOnlyDictionary<int, string> userNames)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(leaveTypeNames);
        ArgumentNullException.ThrowIfNull(linkSchemeNames);
        ArgumentNullException.ThrowIfNull(userNames);

        string Status(EmployeeExtraLeaveTypeHistory h) => h.Status == AssignmentStatus.Superseded && h.SupersededBySchemeLinkId is int link
            ? $"Superseded by {linkSchemeNames.GetValueOrDefault(link) ?? $"scheme link {link.ToString(CultureInfo.InvariantCulture)}"}"
            : h.Status.ToString();

        var entries = new List<ExtraLeaveTypeHistoryEntry>();
        foreach (var row in snapshots.GroupBy(h => h.EmployeeLeaveTypeId))
        {
            EmployeeExtraLeaveTypeHistory? previous = null;
            foreach (var snapshot in row.OrderBy(h => h.ChangedDate).ThenBy(h => h.Id))
            {
                var changes = new List<HistoryFieldChange>();
                void Add(string field, string? before, string now)
                {
                    if (previous is null || !string.Equals(before, now, StringComparison.Ordinal))
                    {
                        changes.Add(new(field, previous is null ? null : before, now));
                    }
                }

                Add("Start Date", previous is null ? null : AssignmentRules.Date(previous.StartDate), AssignmentRules.Date(snapshot.StartDate));
                Add("End Date", previous is null ? null : EndText(previous.EndDate), EndText(snapshot.EndDate));
                Add("Reason", previous?.Reason, snapshot.Reason);
                Add("Status", previous is null ? null : Status(previous), Status(snapshot));
                if (previous is null && snapshot.SplitFromId is int from)
                {
                    changes.Add(new("Split From", null, $"Additional Leave Type {from.ToString(CultureInfo.InvariantCulture)}"));
                }

                var name = leaveTypeNames.GetValueOrDefault(snapshot.LeaveTypeId)
                    ?? $"Leave Type {snapshot.LeaveTypeId.ToString(CultureInfo.InvariantCulture)}";
                entries.Add(new ExtraLeaveTypeHistoryEntry(
                    snapshot.Id,
                    snapshot.EmployeeLeaveTypeId,
                    $"{name} (additional)",
                    snapshot.ChangeType,
                    snapshot.EffectiveDate,
                    snapshot.ChangedBy,
                    userNames.GetValueOrDefault(snapshot.ChangedBy),
                    snapshot.ChangedDate,
                    snapshot.ChangeReason,
                    changes));
                previous = snapshot;
            }
        }

        return [.. entries.OrderByDescending(e => e.ChangedDate).ThenByDescending(e => e.Id)];
    }

    private static string EndText(DateOnly end) => end == AssignmentDetails.OpenEnd ? "Open-ended" : AssignmentRules.Date(end);
}
