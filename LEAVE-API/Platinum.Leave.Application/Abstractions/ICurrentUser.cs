namespace Platinum.Leave.Application.Abstractions;

/// <summary>
/// The logged-in user performing the current request, as recorded in CreatedBy/ModifiedBy audit columns.
/// </summary>
public interface ICurrentUser
{
    /// <summary>User_UserDetail.User_ID.</summary>
    int UserId { get; }
}
