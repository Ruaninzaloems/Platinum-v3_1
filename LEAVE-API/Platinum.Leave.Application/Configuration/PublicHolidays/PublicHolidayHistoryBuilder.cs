using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration.PublicHolidays;
using static Platinum.Leave.Application.Configuration.PublicHolidays.PublicHolidayLabels;

namespace Platinum.Leave.Application.Configuration.PublicHolidays;

/// <summary>
/// One entry of the Public Holiday History panel (most recent first). For a Baseline, <see cref="ChangedBy"/> is null:
/// <see cref="EffectiveDate"/> and <see cref="ChangedDate"/> are when V2 observed the state, <see cref="RecordedBy"/>
/// is whose save triggered the observation, and <see cref="Note"/> explains this with the source's own metadata.
/// </summary>
public sealed record PublicHolidayHistoryEntry(
    long Id,
    PublicHolidayChangeType ChangeType,
    DateOnly EffectiveDate,
    int? ChangedBy,
    string? ChangedByName,
    int RecordedBy,
    string? RecordedByName,
    DateTime ChangedDate,
    bool IsBaseline,
    string? Note,
    IReadOnlyList<HistoryFieldChange> Changes);

/// <summary>Turns snapshots into field-level changes, comparing each with the previous snapshot of the same holiday.</summary>
public static class PublicHolidayHistoryBuilder
{
    private sealed record Field(string Label, Func<PublicHolidayHistory, string> Value, bool ListWhenFirst);

    private static readonly Field[] Fields =
    [
        new("Description", s => s.HolidayDesc, true),
        new("Date", s => DayMonth(s.HolidayDate.Month, s.HolidayDate.Day), true),
        new("Year From", s => s.CalendarYearFrom ?? "—", true),
        new("Year To", s => s.CalendarYearTo ?? "—", true),
        new("Applies", s => s.YearRange.IsValid ? Applicability(s.YearRange) : $"Needs correction: {s.YearRange.Issue}", true),
        new("Status", s => Status(s.Enabled), true),
        new("Tax Year (legacy)", s => s.TaxYear ?? "—", false),
        new("Day Type ID (legacy)", s => s.DayTypeId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—", false),
    ];

    public static IReadOnlyList<PublicHolidayHistoryEntry> Build(
        IEnumerable<PublicHolidayHistory> snapshots,
        IReadOnlyDictionary<int, string> userNames)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(userNames);

        var entries = new List<PublicHolidayHistoryEntry>();
        PublicHolidayHistory? previous = null;
        foreach (var snapshot in snapshots.OrderBy(s => s.ChangedDate).ThenBy(s => s.Id))
        {
            entries.Add(new PublicHolidayHistoryEntry(
                snapshot.Id,
                snapshot.ChangeType,
                snapshot.EffectiveDate,
                snapshot.ChangedBy,
                snapshot.ChangedBy is int changedBy ? userNames.GetValueOrDefault(changedBy) : null,
                snapshot.RecordedBy,
                userNames.GetValueOrDefault(snapshot.RecordedBy),
                snapshot.ChangedDate,
                snapshot.IsBaseline,
                snapshot.IsBaseline ? BaselineNote(previous, snapshot, userNames) : null,
                Diff(previous, snapshot)));
            previous = snapshot;
        }

        entries.Reverse();
        return entries;
    }

    private static List<HistoryFieldChange> Diff(PublicHolidayHistory? previous, PublicHolidayHistory snapshot)
    {
        var changes = new List<HistoryFieldChange>();
        foreach (var field in Fields)
        {
            var now = field.Value(snapshot);
            if (previous is null)
            {
                if (field.ListWhenFirst)
                {
                    changes.Add(new(field.Label, null, now));
                }

                continue;
            }

            var before = field.Value(previous);
            if (!string.Equals(before, now, StringComparison.Ordinal))
            {
                changes.Add(new(field.Label, before, now));
            }
        }

        return changes;
    }

    private static string BaselineNote(PublicHolidayHistory? previous, PublicHolidayHistory snapshot, IReadOnlyDictionary<int, string> userNames)
    {
        var what = previous is null
            ? "The values found when Platinum Leave V2 first saved a change to this holiday."
            : "This holiday was changed outside Platinum Leave V2 after the previous entry; these are the values V2 found.";
        var source = $" Source record: captured {Stored(snapshot.DateCaptured)} by {User(snapshot.CapturerId, userNames)}" +
            (snapshot.DateModified is DateTime modified
                ? $"; last modified {Stored(modified)} by {(snapshot.ModifierId is int modifier ? User(modifier, userNames) : "an unknown user")}"
                : "; never modified") +
            " (timestamps as stored by the source system).";
        return what +
            " The effective date and time show when V2 observed this state, not when it was set; who set it is not known." +
            source;
    }

    private static string User(int userId, IReadOnlyDictionary<int, string> userNames) =>
        userNames.GetValueOrDefault(userId) is { } name
            ? name
            : $"user {userId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}
