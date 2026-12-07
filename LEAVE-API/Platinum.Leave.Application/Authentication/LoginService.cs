namespace Platinum.Leave.Application.Authentication;

/// <summary>
/// Validates a user name and password against User_UserDetail. Account restrictions (enabled, dates, expiry,
/// lockout) are deliberately not applied yet.
/// </summary>
public sealed class LoginService(IUserCredentialStore users, IPasswordVerifier passwordVerifier)
{
    /// <summary>User_UserDetail.UserName is varchar(100).</summary>
    public const int MaxUserNameLength = 100;

    // A well-formed EMS hash of no real password, verified when the user name is unknown so that a missing
    // user takes as long as a wrong password (no user-name enumeration by timing).
    private const string UnknownUserHash = "1000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    /// <returns>The user when the credentials are valid; otherwise null (no reason is given, to avoid enumeration).</returns>
    public async Task<AuthenticatedUser?> AuthenticateAsync(string? userName, string? password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userName) || userName.Length > MaxUserNameLength || string.IsNullOrEmpty(password))
        {
            return null;
        }

        var user = await users.FindByUserNameAsync(userName, cancellationToken);
        if (user is null)
        {
            passwordVerifier.Verify(password, UnknownUserHash);
            return null;
        }

        return passwordVerifier.Verify(password, user.PasswordHash)
            ? new AuthenticatedUser(user.UserId, user.UserName, user.FirstName, user.LastName)
            : null;
    }
}
