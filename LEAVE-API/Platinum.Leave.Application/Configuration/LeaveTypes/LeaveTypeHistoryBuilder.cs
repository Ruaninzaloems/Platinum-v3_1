using Platinum.Leave.Domain.Configuration.LeaveTypes;
using static Platinum.Leave.Application.Configuration.LeaveTypes.LeaveTypeLabels;

namespace Platinum.Leave.Application.Configuration.LeaveTypes;

public sealed record HistoryFieldChange(string Field, string? PreviousValue, string? NewValue);

/// <summary>
/// One recorded change, most recent first in lists. Rule entries also identify the rule (it may since have been
/// deleted). For a creation every populated field is listed with no previous value.
/// </summary>
public sealed record HistoryEntry(
    long Id,
    ConfigurationChangeType ChangeType,
    DateOnly EffectiveDate,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate,
    int? RuleId,
    int? DeductionPriority,
    string? RuleDescription,
    IReadOnlyList<HistoryFieldChange> Changes);

/// <summary>Turns full snapshots into field-level changes by comparing each snapshot with the previous one of the same record.</summary>
public static class LeaveTypeHistoryBuilder
{
    private sealed record Field<T>(string Label, Func<T, string?> Value);

    public static IReadOnlyList<HistoryEntry> ForLeaveType(
        IEnumerable<LeaveTypeHistory> snapshots,
        IReadOnlyDictionary<int, string> classifications,
        IReadOnlyDictionary<int, string> genders,
        IReadOnlyDictionary<int, string> userNames)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        var fields = TypeFields(classifications, genders);
        var entries = new List<HistoryEntry>();
        LeaveTypeHistory? previous = null;
        foreach (var snapshot in snapshots.OrderBy(s => s.ChangedDate).ThenBy(s => s.Id))
        {
            entries.Add(new HistoryEntry(
                snapshot.Id,
                snapshot.ChangeType,
                snapshot.EffectiveDate,
                snapshot.ChangedBy,
                userNames.GetValueOrDefault(snapshot.ChangedBy),
                snapshot.ChangedDate,
                RuleId: null,
                DeductionPriority: null,
                RuleDescription: null,
                Diff(fields, previous, snapshot)));
            previous = snapshot;
        }

        entries.Reverse();
        return entries;
    }

    /// <param name="salaryHeadNames">EMS salary head names by id, for "Salary Heads Counted as Worked"; an unknown id shows as its number.</param>
    public static IReadOnlyList<HistoryEntry> ForRules(
        IEnumerable<LeaveTypeRuleHistory> snapshots,
        IReadOnlyDictionary<int, string> userNames,
        IReadOnlyDictionary<int, string>? salaryHeadNames = null)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        var ruleFields = RuleFields(salaryHeadNames ?? new Dictionary<int, string>());
        var entries = new List<HistoryEntry>();
        foreach (var rule in snapshots.GroupBy(s => s.LeaveTypeRuleId))
        {
            LeaveTypeRuleHistory? previous = null;
            foreach (var snapshot in rule.OrderBy(s => s.ChangedDate).ThenBy(s => s.Id))
            {
                var changes = snapshot.ChangeType == ConfigurationChangeType.Deleted
                    ? Removed(snapshot)
                    : Diff(ruleFields, previous, snapshot);
                entries.Add(new HistoryEntry(
                    snapshot.Id,
                    snapshot.ChangeType,
                    snapshot.EffectiveDate,
                    snapshot.ChangedBy,
                    userNames.GetValueOrDefault(snapshot.ChangedBy),
                    snapshot.ChangedDate,
                    snapshot.LeaveTypeRuleId,
                    snapshot.DeductionPriority,
                    snapshot.Description,
                    changes));
                previous = snapshot;
            }
        }

        return [.. entries.OrderByDescending(e => e.ChangedDate).ThenByDescending(e => e.Id)];
    }

    private static List<HistoryFieldChange> Diff<T>(IReadOnlyList<Field<T>> fields, T? previous, T current)
        where T : class
    {
        var changes = new List<HistoryFieldChange>();
        foreach (var field in fields)
        {
            var now = field.Value(current);
            var before = previous is null ? null : field.Value(previous);
            if (previous is null ? now is not null : !string.Equals(before, now, StringComparison.Ordinal))
            {
                changes.Add(new HistoryFieldChange(field.Label, before, now));
            }
        }

        return changes;
    }

    private static List<HistoryFieldChange> Removed(LeaveTypeRuleHistory snapshot) =>
    [
        new("Deduction Priority", Number(snapshot.DeductionPriority), null),
        new("Deduction Priority Description", snapshot.Description, null),
    ];

    private static List<Field<LeaveTypeHistory>> TypeFields(
        IReadOnlyDictionary<int, string> classifications,
        IReadOnlyDictionary<int, string> genders) =>
    [
        new("Description", s => s.Description),
        new("Leave Classification", s => classifications.GetValueOrDefault(s.LeaveClassificationId) ?? Number(s.LeaveClassificationId)),
        new("Leave Base Type", s => Of(s.LeaveBaseType)),
        new("Include Public Holidays", s => YesNo(s.IncludePublicHolidays)),
        new("Balance Unit", s => Of(s.BalanceUnit)),
        new("Applicable Gender", s => s.ApplicableGenderId is int id ? genders.GetValueOrDefault(id) ?? Number(id) : "All"),
        new("Leave Type Period", s => Of(s.CycleStartBasis)),
        new("Cycle Start Date", s => Date(s.CycleStartDate)),
        new("Cycle Length (Months)", s => Number(s.CycleLengthMonths)),
        new("Max Accumulation", s => Number(s.MaxAccumulation)),
        new("Display Balance on Payslip", s => YesNo(s.DisplayBalanceOnPayslip)),
        new("Document Required", s => YesNo(s.DocumentRequired)),
        new("Document Required After (Days)", s => Number(s.DocumentRequiredAfterDays)),
        new("Document Required After Occurrences", s => Number(s.DocumentRequiredAfterOccurrences)),
        new("Occurrences Period (Weeks)", s => Number(s.DocumentOccurrencePeriodWeeks)),
        new("Allow Negative Balance", s => YesNo(s.AllowNegativeBalance)),
        new("Negative Balance Limit", s => Number(s.NegativeBalanceLimit)),
        new("Allow Encashment", s => YesNo(s.AllowEncashment)),
        new("Minimum Encashment", s => Number(s.MinEncashment)),
        new("Maximum Encashment", s => Number(s.MaxEncashment)),
        new("Encash on Termination", s => YesNo(s.EncashOnTermination)),
        new("Start Date", s => Date(s.StartDate)),
        new("End Date", s => EndDate(s.EndDate)),
    ];

    private static string? SalaryHeads(string? ids, IReadOnlyDictionary<int, string> names) =>
        ids is null
            ? null
            : string.Join(", ", ids.Split(',').Select(id =>
                int.TryParse(id, System.Globalization.CultureInfo.InvariantCulture, out var value) && names.TryGetValue(value, out var name) ? name : id));

    private static List<Field<LeaveTypeRuleHistory>> RuleFields(IReadOnlyDictionary<int, string> salaryHeadNames) =>
    [
        new("Deduction Priority", s => Number(s.DeductionPriority)),
        new("Deduction Priority Description", s => s.Description),
        new("Start Period", s => Number(s.ServiceFrom)),
        new("End Period", s => Number(s.ServiceTo) ?? "No limit"),
        new("Period Interval", s => Of(s.ServiceUnit)),
        new("Accrual Interval", s => Of(s.AccrualInterval)),
        new("Accrual", s => Number(s.AccrualAmount)),
        new("Per Days/Hours Worked", s => Number(s.AccrualPerUnitsWorked)),
        new("Salary Heads Counted as Worked", s => SalaryHeads(s.SalaryHeadIds, salaryHeadNames)),
        new("Balance Unit", s => Of(s.BalanceUnit)),
        new("Max Accumulation", s => Number(s.MaxAccumulation)),
        new("Enable Pro-Rata Accrual", s => YesNo(s.ProRataAccrual)),
        new("Enable Pro-Rata on Termination", s => YesNo(s.ProRataOnTermination)),
        new("Allow Carry Forward", s => YesNo(s.AllowCarryForward)),
        new("Maximum Carry Forward", s => Number(s.MaxCarryForward)),
        new("Carry Forward Expiry Period (Days)", s => Number(s.CarryForwardExpiryDays)),
        new("Carry Forward Balance Threshold", s => Number(s.CarryForwardBalanceThreshold)),
        new("Forfeit Unused Leave", s => YesNo(s.ForfeitUnusedLeave)),
        new("Leave Entitlement", s => Of(s.PaymentType)),
        new("Commitment", s => YesNo(s.Commitment)),
        new("Start Date", s => Date(s.StartDate)),
        new("End Date", s => EndDate(s.EndDate)),
    ];
}
