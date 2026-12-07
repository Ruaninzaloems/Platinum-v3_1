using Platinum.Leave.Domain.Configuration.PublicHolidays;

namespace Platinum.Leave.Application.Configuration.PublicHolidays;

/// <summary>dbo.Const_Holiday (existing EMS table, structure unchanged) and dbo.Leave_PublicHolidayHistory.</summary>
public interface IPublicHolidayRepository
{
    /// <summary>Every row, including disabled ones and ones whose year range needs correction (read-only).</summary>
    Task<IReadOnlyList<PublicHoliday>> GetAllAsync(CancellationToken cancellationToken);

    /// <summary>The row as currently stored (read-only); null when it does not exist.</summary>
    Task<PublicHoliday?> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>V2 history of one holiday, oldest first (ChangedDate, then Id).</summary>
    Task<IReadOnlyList<PublicHolidayHistory>> GetHistoryAsync(int holidayId, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction that holds the exclusive application lock serialising V2 public
    /// holiday saves, so overlap validation and the write cannot interleave with another V2 save. Commits only when
    /// the result succeeded; otherwise rolls back. Throws <see cref="Abstractions.ConfigurationLockUnavailableException"/>
    /// when the lock cannot be acquired.
    /// </summary>
    Task<OperationResult<T>> ExecuteLockedAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    /// <summary>Inserts a new row and assigns its Id.</summary>
    Task InsertAsync(PublicHoliday holiday, CancellationToken cancellationToken);

    /// <summary>
    /// Writes <paramref name="updated"/> in one UPDATE that only matches while the stored row still has
    /// <paramref name="expected"/>'s DateModified (or, when that is NULL, a NULL DateModified and the same DateCaptured).
    /// Returns false when nothing matched: the row changed or was removed since it was read.
    /// </summary>
    Task<bool> TryUpdateAsync(PublicHoliday updated, PublicHoliday expected, CancellationToken cancellationToken);

    Task AddHistoryAsync(IReadOnlyList<PublicHolidayHistory> history, CancellationToken cancellationToken);
}

/// <summary>Checks text against Const_Holiday.HolidayDesc as the database defines it (type, collation code page, size).</summary>
public interface IHolidayDescriptionStorage
{
    Task<TextStorageCheck> CheckAsync(string text, CancellationToken cancellationToken);
}

/// <param name="UnsupportedCharacters">Distinct characters the column's encoding cannot store, in order of appearance.</param>
/// <param name="StoredLength">Length the supported text takes in the column's unit (bytes for varchar).</param>
/// <param name="MaxStoredLength">The column's maximum in the same unit.</param>
/// <param name="Encoding">Description of the column encoding, for messages (e.g. "code page 1252").</param>
public sealed record TextStorageCheck(
    IReadOnlyList<string> UnsupportedCharacters,
    int StoredLength,
    int MaxStoredLength,
    string Encoding)
{
    public bool Fits => UnsupportedCharacters.Count == 0 && StoredLength <= MaxStoredLength;
}
