namespace Platinum.Leave.Application.Authentication;

/// <summary>Reads login credentials from the existing EMS user table (User_UserDetail). Never writes.</summary>
public interface IUserCredentialStore
{
    /// <summary>Finds the user by user name using the database's matching rules (as EMS's User_ValidateUser_sp does).</summary>
    Task<UserCredential?> FindByUserNameAsync(string userName, CancellationToken cancellationToken);
}

public sealed record UserCredential(int UserId, string UserName, string FirstName, string LastName, string PasswordHash);
