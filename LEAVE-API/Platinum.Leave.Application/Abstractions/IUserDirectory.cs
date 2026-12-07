namespace Platinum.Leave.Application.Abstractions;

/// <summary>
/// Read-only lookup of Platinum users (User_UserDetail), e.g. to show who last changed a record.
/// </summary>
public interface IUserDirectory
{
    /// <summary>Display names ("First Last") keyed by User_ID; unknown IDs are omitted.</summary>
    Task<IReadOnlyDictionary<int, string>> GetDisplayNamesAsync(IEnumerable<int> userIds, CancellationToken cancellationToken);
}
