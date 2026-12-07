namespace Platinum.Leave.Application.Authentication;

/// <summary>Verifies a password against a hash stored in User_UserDetail.Password. Verification only.</summary>
public interface IPasswordVerifier
{
    /// <summary>True when <paramref name="password"/> matches <paramref name="storedHash"/>; false for a wrong password or an unrecognised hash.</summary>
    bool Verify(string password, string storedHash);
}
