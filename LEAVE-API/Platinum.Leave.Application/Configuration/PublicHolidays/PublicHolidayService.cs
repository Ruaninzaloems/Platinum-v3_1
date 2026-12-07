using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.PublicHolidays;
using static Platinum.Leave.Application.Configuration.PublicHolidays.PublicHolidayLabels;

namespace Platinum.Leave.Application.Configuration.PublicHolidays;

/// <summary>
/// Public Holiday configuration on the existing dbo.Const_Holiday table. Every save runs under an exclusive application
/// lock (so overlap validation cannot race another V2 save), applies optimistic concurrency inside the UPDATE itself,
/// and writes its history in the same transaction. Holidays are disabled or ended, never deleted.
/// <para>
/// Out of scope for this phase (documented, not implemented): rebuilding V2 or legacy employee calendars and
/// recalculating leave, balances or payroll when holidays change.
/// </para>
/// </summary>
public sealed class PublicHolidayService(
    IPublicHolidayRepository repository,
    IHolidayDescriptionStorage descriptionStorage,
    IUserDirectory users,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    /// <summary>Request flag confirming a change that alters past holiday dates; also the error field asking for it.</summary>
    public const string ConfirmHistoricalChangeField = "ConfirmHistoricalChange";

    private const string ChangedMessage =
        "This public holiday was changed by another user after you opened it. Reload it to see the current values, then make your changes again.";

    private const string LockMessage =
        "Another public holiday change is being saved right now, so this one was not saved. Wait a moment, then submit again.";

    /// <summary>Today in the server's local calendar: the effective date of changes made now.</summary>
    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public Task<IReadOnlyList<PublicHoliday>> GetAllAsync(CancellationToken cancellationToken) => repository.GetAllAsync(cancellationToken);

    public Task<PublicHoliday?> GetAsync(int id, CancellationToken cancellationToken) => repository.GetAsync(id, cancellationToken);

    public async Task<OperationResult<PublicHoliday>> CreateAsync(
        PublicHolidayDetails details,
        bool confirmHistoricalChange,
        CancellationToken cancellationToken)
    {
        var errors = await ValidateAsync(details, cancellationToken);
        if (errors.Count > 0)
        {
            return OperationResult.Invalid<PublicHoliday>(errors);
        }

        var userId = currentUser.UserId;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var today = Today;
        var holiday = PublicHoliday.Create(details, userId, now);
        if (HistoricalChangeError(null, holiday, today, confirmHistoricalChange) is { } historical)
        {
            return OperationResult.Invalid<PublicHoliday>([historical]);
        }

        return await LockedAsync(async () =>
        {
            if (await OverlapErrorAsync(holiday, cancellationToken) is { } overlap)
            {
                return OperationResult.Invalid<PublicHoliday>([overlap]);
            }

            await repository.InsertAsync(holiday, cancellationToken);
            await repository.AddHistoryAsync(
                [PublicHolidayHistory.Change(holiday, PublicHolidayChangeType.Created, today, userId, now)],
                cancellationToken);
            return OperationResult.Succeeded(holiday);
        }, cancellationToken);
    }

    /// <summary>
    /// Saves new values over the version the user opened. Enabling, disabling and ending a recurring holiday (a new
    /// Year To) are all edits. Before the first V2 change, or when the row was changed outside V2 since its last
    /// snapshot, the row as found is recorded as a Baseline (not attributed to the current user).
    /// </summary>
    public async Task<OperationResult<PublicHoliday>> UpdateAsync(
        int id,
        long version,
        PublicHolidayDetails details,
        bool confirmHistoricalChange,
        CancellationToken cancellationToken)
    {
        var errors = await ValidateAsync(details, cancellationToken);
        if (errors.Count > 0)
        {
            return OperationResult.Invalid<PublicHoliday>(errors);
        }

        return await LockedAsync(async () =>
        {
            var current = await repository.GetAsync(id, cancellationToken);
            if (current is null)
            {
                return OperationResult.NotFound<PublicHoliday>("The public holiday no longer exists.");
            }

            if (current.Version != version)
            {
                return OperationResult.Conflict<PublicHoliday>(ChangedMessage);
            }

            if (current.HasSameValues(details))
            {
                return OperationResult.Succeeded(current);
            }

            var userId = currentUser.UserId;
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var today = Today;
            var updated = current.WithChanges(details, userId, LegacyDateTime.NextAfter(now, current.LastChanged));

            if (HistoricalChangeError(current, updated, today, confirmHistoricalChange) is { } historical)
            {
                return OperationResult.Invalid<PublicHoliday>([historical]);
            }

            if (await OverlapErrorAsync(updated, cancellationToken) is { } overlap)
            {
                return OperationResult.Invalid<PublicHoliday>([overlap]);
            }

            var history = new List<PublicHolidayHistory>();
            var latest = (await repository.GetHistoryAsync(id, cancellationToken))
                .OrderBy(row => row.ChangedDate)
                .ThenBy(row => row.Id)
                .LastOrDefault();
            if (latest is null || !latest.MatchesSource(current))
            {
                history.Add(PublicHolidayHistory.Baseline(current, today, userId, now));
            }

            // The UPDATE itself re-checks the version, so a change made between the read above and this write
            // (e.g. through the legacy EMS page, which does not take the V2 lock) is never overwritten.
            if (!await repository.TryUpdateAsync(updated, current, cancellationToken))
            {
                return OperationResult.Conflict<PublicHoliday>(ChangedMessage);
            }

            history.Add(PublicHolidayHistory.Change(updated, PublicHolidayHistory.ChangeTypeFor(current, updated), today, userId, now));
            await repository.AddHistoryAsync(history, cancellationToken);
            return OperationResult.Succeeded(updated);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<PublicHolidayHistoryEntry>?> GetHistoryAsync(int id, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(id, cancellationToken) is null)
        {
            return null;
        }

        var history = await repository.GetHistoryAsync(id, cancellationToken);
        var names = await users.GetDisplayNamesAsync(
            history.SelectMany(row => new[] { row.ChangedBy, row.RecordedBy, row.CapturerId, row.ModifierId }).OfType<int>().Distinct(),
            cancellationToken);
        return PublicHolidayHistoryBuilder.Build(history, names);
    }

    private async Task<OperationResult<PublicHoliday>> LockedAsync(
        Func<Task<OperationResult<PublicHoliday>>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            return await repository.ExecuteLockedAsync(work, cancellationToken);
        }
        catch (ConfigurationLockUnavailableException)
        {
            return OperationResult.Conflict<PublicHoliday>(LockMessage);
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<PublicHoliday>(ChangedMessage);
        }
    }

    private async Task<List<FieldError>> ValidateAsync(PublicHolidayDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var errors = details.Validate().ToList();
        var description = details.TrimmedDescription;
        if (string.IsNullOrEmpty(description) || errors.Any(error => error.Field == nameof(PublicHolidayDetails.Description)))
        {
            return errors;
        }

        var storage = await descriptionStorage.CheckAsync(description, cancellationToken);
        if (storage.UnsupportedCharacters.Count > 0)
        {
            errors.Add(new(nameof(PublicHolidayDetails.Description),
                $"Description contains characters the database cannot store ({storage.Encoding}): " +
                $"{string.Join(", ", storage.UnsupportedCharacters.Select(Describe))}. Remove or replace them."));
        }
        else if (storage.StoredLength > storage.MaxStoredLength)
        {
            errors.Add(new(nameof(PublicHolidayDetails.Description),
                $"Description is too long to store: it needs {storage.StoredLength} of the {storage.MaxStoredLength} units the column allows ({storage.Encoding})."));
        }

        return errors;
    }

    /// <summary>Changes that alter past holiday dates need explicit confirmation.</summary>
    private static FieldError? HistoricalChangeError(PublicHoliday? before, PublicHoliday after, DateOnly today, bool confirmed)
    {
        if (confirmed || PublicHoliday.FirstPastDifference(before, after, today) is not DateOnly date)
        {
            return null;
        }

        return new FieldError(ConfirmHistoricalChangeField,
            $"This change alters which past dates are public holidays (for example {Date(date)}). " +
            "Historical holiday interpretation may change for anything that reads these dates. " +
            "Existing leave transactions and balances are not recalculated. Confirm to save it.");
    }

    /// <summary>An enabled holiday may not share its day and month with another enabled holiday in overlapping years.</summary>
    private async Task<FieldError?> OverlapErrorAsync(PublicHoliday candidate, CancellationToken cancellationToken)
    {
        if (!candidate.Enabled || !candidate.YearRange.IsValid)
        {
            return null;
        }

        var clash = (await repository.GetAllAsync(cancellationToken))
            .Where(candidate.ConflictsWith)
            .OrderBy(holiday => holiday.Id)
            .FirstOrDefault();
        return clash is null
            ? null
            : new FieldError(string.Empty,
                $"\"{clash.Description}\" (ID {clash.Id.ToString(CultureInfo.InvariantCulture)}) is already an enabled public holiday on " +
                $"{DayMonth(clash.Month, clash.Day)} ({Applicability(clash.YearRange)}), and its years overlap these. " +
                "Disable it or end it before these years, or change the date or years.");
    }

    private static string Describe(string character)
    {
        var codes = string.Join("+", character.EnumerateRunes().Select(rune => $"U+{rune.Value:X4}"));
        return character.Any(char.IsControl) ? codes : $"\"{character}\" ({codes})";
    }
}
