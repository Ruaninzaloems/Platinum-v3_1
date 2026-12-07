using System.Globalization;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Configuration.LeaveTypes;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Configuration.LeaveReasons;

namespace Platinum.Leave.Application.Configuration.LeaveReasons;

/// <summary>dbo.Leave_Reason and dbo.Leave_ReasonHistory, plus the V2 Leave Types reasons belong to.</summary>
public interface ILeaveReasonRepository
{
    Task<IReadOnlyList<LeaveReason>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>The reason as stored (read-only); null when it does not exist.</summary>
    Task<LeaveReason?> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>
    /// A reason of <paramref name="leaveTypeId"/> whose description matches ignoring case and surrounding whitespace,
    /// enabled or not, other than <paramref name="excludingId"/>.
    /// </summary>
    Task<LeaveReason?> FindDuplicateAsync(int leaveTypeId, string description, int? excludingId, CancellationToken cancellationToken);

    Task<IReadOnlyList<LeaveTypeChoice>> GetLeaveTypesAsync(CancellationToken cancellationToken);

    /// <summary>History of one reason, oldest first (ChangedDate, then Id).</summary>
    Task<IReadOnlyList<LeaveReasonHistory>> GetHistoryAsync(int leaveReasonId, CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="work"/> in one transaction, committing only when it succeeds.</summary>
    Task<OperationResult<T>> ExecuteInTransactionAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    /// <summary>Inserts the reason and assigns its Id; throws UniqueConstraintViolationException on a duplicate.</summary>
    Task InsertAsync(LeaveReason reason, CancellationToken cancellationToken);

    /// <summary>
    /// Writes <paramref name="updated"/> in one UPDATE that matches only while the row still has <paramref name="expected"/>'s
    /// ModifiedDate (or, when that is NULL, a NULL ModifiedDate and the same CreatedDate). False when nothing matched.
    /// Throws UniqueConstraintViolationException on a duplicate.
    /// </summary>
    Task<bool> TryUpdateAsync(LeaveReason updated, LeaveReason expected, CancellationToken cancellationToken);

    Task AddHistoryAsync(LeaveReasonHistory history, CancellationToken cancellationToken);
}

/// <summary>A V2 Leave Type a reason can belong to.</summary>
public sealed record LeaveTypeChoice(int Id, string Description, DateOnly StartDate, DateOnly EndDate);

/// <summary>
/// Reasons for Leave configuration. Each reason belongs to exactly one V2 Leave Type, fixed at creation; new reasons only
/// for Leave Types that have not ended. Descriptions are unique within a Leave Type ignoring case and surrounding
/// whitespace, including disabled reasons (re-enable instead). Reasons are disabled, never deleted. Every change and its
/// history are saved in one transaction; the UPDATE itself checks the version.
/// <para>V3 makes the reason mandatory on leave requests; that is enforced in the leave-request phase, not here.</para>
/// </summary>
public sealed class LeaveReasonService(
    ILeaveReasonRepository repository,
    IUserDirectory users,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string UniqueDescriptionIndex = "UX_Leave_Reason_LeaveType_Description";

    private const string ChangedMessage =
        "This reason was changed by another user after you opened it. Reload it to see their changes, then make your edits again.";

    public DateOnly Today => DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);

    public Task<IReadOnlyList<LeaveReason>> GetAllAsync(CancellationToken cancellationToken) => repository.GetAllAsync(cancellationToken);

    public Task<LeaveReason?> GetAsync(int id, CancellationToken cancellationToken) => repository.GetAsync(id, cancellationToken);

    public Task<IReadOnlyList<LeaveTypeChoice>> GetLeaveTypesAsync(CancellationToken cancellationToken) =>
        repository.GetLeaveTypesAsync(cancellationToken);

    public async Task<OperationResult<LeaveReason>> CreateAsync(LeaveReasonDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var errors = details.Validate().ToList();
        if (details.LeaveTypeId is int leaveTypeId)
        {
            var type = (await repository.GetLeaveTypesAsync(cancellationToken)).FirstOrDefault(t => t.Id == leaveTypeId);
            if (type is null)
            {
                errors.Add(new(nameof(LeaveReasonDetails.LeaveTypeId), "Select a valid Leave Type."));
            }
            else if (type.EndDate < Today)
            {
                errors.Add(new(nameof(LeaveReasonDetails.LeaveTypeId),
                    $"{type.Description} ended on {type.EndDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}; new reasons can only be added to Leave Types that have not ended."));
            }
        }

        if (errors.Count == 0 && await DuplicateErrorAsync(details.LeaveTypeId!.Value, details.TrimmedDescription!, null, cancellationToken) is { } duplicate)
        {
            errors.Add(duplicate);
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveReason>(errors);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var reason = LeaveReason.Create(details, userId, now);
        return await SaveAsync(details, async () =>
        {
            await repository.InsertAsync(reason, cancellationToken);
            await repository.AddHistoryAsync(LeaveReasonHistory.Capture(reason, LeaveReasonChangeType.Created, Today, userId, now), cancellationToken);
            return OperationResult.Succeeded(reason);
        }, cancellationToken);
    }

    /// <summary>Saves a new description and/or Enabled flag over the version the user opened. The Leave Type cannot change.</summary>
    public async Task<OperationResult<LeaveReason>> UpdateAsync(int id, long version, LeaveReasonDetails details, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(details);

        var current = await repository.GetAsync(id, cancellationToken);
        if (current is null)
        {
            return OperationResult.NotFound<LeaveReason>("The reason no longer exists.");
        }

        if (current.Version != version)
        {
            return OperationResult.Conflict<LeaveReason>(ChangedMessage);
        }

        var errors = details.Validate().ToList();
        if (details.LeaveTypeId is int requested && requested != current.LeaveTypeId)
        {
            errors.Add(new(nameof(LeaveReasonDetails.LeaveTypeId),
                "The Leave Type of a reason cannot be changed. Disable this reason and add a new one for the other Leave Type."));
        }

        if (errors.Count == 0 && await DuplicateErrorAsync(current.LeaveTypeId, details.TrimmedDescription!, id, cancellationToken) is { } duplicate)
        {
            errors.Add(duplicate);
        }

        if (errors.Count > 0)
        {
            return OperationResult.Invalid<LeaveReason>(errors);
        }

        if (current.HasSameValues(details))
        {
            return OperationResult.Succeeded(current);
        }

        var userId = currentUser.UserId;
        var now = UtcNowToTheSecond();
        var updated = current.WithChanges(details, userId, now);
        return await SaveAsync(details, async () =>
        {
            if (!await repository.TryUpdateAsync(updated, current, cancellationToken))
            {
                return OperationResult.Conflict<LeaveReason>(ChangedMessage);
            }

            await repository.AddHistoryAsync(
                LeaveReasonHistory.Capture(updated, LeaveReasonHistory.ChangeTypeFor(current, updated), Today, userId, now),
                cancellationToken);
            return OperationResult.Succeeded(updated);
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<LeaveReasonHistoryEntry>?> GetHistoryAsync(int id, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(id, cancellationToken) is null)
        {
            return null;
        }

        var history = await repository.GetHistoryAsync(id, cancellationToken);
        var types = (await repository.GetLeaveTypesAsync(cancellationToken)).ToDictionary(t => t.Id, t => t.Description);
        var names = await users.GetDisplayNamesAsync(history.Select(h => h.ChangedBy).Distinct(), cancellationToken);
        return LeaveReasonHistoryBuilder.Build(history, types, names);
    }

    private async Task<OperationResult<LeaveReason>> SaveAsync(
        LeaveReasonDetails details,
        Func<Task<OperationResult<LeaveReason>>> work,
        CancellationToken cancellationToken)
    {
        try
        {
            return await repository.ExecuteInTransactionAsync(work, cancellationToken);
        }
        catch (UniqueConstraintViolationException exception) when (exception.IsConstraint(UniqueDescriptionIndex))
        {
            // Another user saved the same description for this Leave Type at the same moment.
            return OperationResult.Invalid<LeaveReason>(nameof(LeaveReasonDetails.Description),
                $"A reason \"{details.TrimmedDescription}\" already exists for this Leave Type.");
        }
        catch (ConcurrencyConflictException)
        {
            return OperationResult.Conflict<LeaveReason>(ChangedMessage);
        }
    }

    private async Task<FieldError?> DuplicateErrorAsync(int leaveTypeId, string description, int? excludingId, CancellationToken cancellationToken)
    {
        var existing = await repository.FindDuplicateAsync(leaveTypeId, description, excludingId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return new FieldError(nameof(LeaveReasonDetails.Description), existing.Enabled
            ? $"A reason \"{existing.Description}\" already exists for this Leave Type (ID {existing.Id})."
            : $"A disabled reason \"{existing.Description}\" already exists for this Leave Type (ID {existing.Id}). Re-enable it instead of adding a new one.");
    }

    // The audit columns store whole seconds; truncate so the returned values match what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}

/// <summary>One entry of the reason History panel, most recent first.</summary>
public sealed record LeaveReasonHistoryEntry(
    long Id,
    LeaveReasonChangeType ChangeType,
    DateOnly EffectiveDate,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate,
    IReadOnlyList<HistoryFieldChange> Changes);

/// <summary>Turns snapshots into field-level changes by comparing each with the previous snapshot of the same reason.</summary>
public static class LeaveReasonHistoryBuilder
{
    public static IReadOnlyList<LeaveReasonHistoryEntry> Build(
        IEnumerable<LeaveReasonHistory> snapshots,
        IReadOnlyDictionary<int, string> leaveTypeNames,
        IReadOnlyDictionary<int, string> userNames)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(leaveTypeNames);
        ArgumentNullException.ThrowIfNull(userNames);

        string TypeName(int id) => leaveTypeNames.GetValueOrDefault(id) ?? $"Leave Type {id}";

        var entries = new List<LeaveReasonHistoryEntry>();
        LeaveReasonHistory? previous = null;
        foreach (var snapshot in snapshots.OrderBy(s => s.ChangedDate).ThenBy(s => s.Id))
        {
            var changes = new List<HistoryFieldChange>();
            void Add(string field, string? before, string now)
            {
                if (previous is null || !string.Equals(before, now, StringComparison.Ordinal))
                {
                    changes.Add(new(field, previous is null ? null : before, now));
                }
            }

            Add("Leave Type", previous is null ? null : TypeName(previous.LeaveTypeId), TypeName(snapshot.LeaveTypeId));
            Add("Description", previous?.Description, snapshot.Description);
            Add("Status", previous is null ? null : Status(previous.Enabled), Status(snapshot.Enabled));

            entries.Add(new LeaveReasonHistoryEntry(
                snapshot.Id,
                snapshot.ChangeType,
                snapshot.EffectiveDate,
                snapshot.ChangedBy,
                userNames.GetValueOrDefault(snapshot.ChangedBy),
                snapshot.ChangedDate,
                changes));
            previous = snapshot;
        }

        entries.Reverse();
        return entries;
    }

    private static string Status(bool enabled) => enabled ? "Enabled" : "Disabled";
}
