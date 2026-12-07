namespace Platinum.Leave.Application.Authentication;

/// <summary>
/// A user whose credentials have been verified against User_UserDetail.
/// <see cref="UserId"/> is User_UserDetail.User_ID, the identity used for audit, approvals and (later) permissions.
/// </summary>
public sealed record AuthenticatedUser(int UserId, string UserName, string FirstName, string LastName)
{
    public string DisplayName => $"{FirstName} {LastName}".Trim();
}
