using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Assets.Security;

/// <summary>
/// Binds a signed session to the unchanged account credential, not merely its numeric ID.
/// Hybrid API routing may restore the same imported account in either backend, but never
/// an unrelated account that happens to have the same ID or username.
/// </summary>
public static class LegacySessionBinding
{
    public static string Create(LegacyAccount account, byte[] secret)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            purpose = "assets-legacy-account-binding",
            account.Id, account.Username, account.PasswordHash
        });
        try
        {
            return Convert.ToBase64String(HMACSHA256.HashData(secret, bytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public static bool Matches(string? binding, LegacyAccount account, byte[] secret)
    {
        if (string.IsNullOrWhiteSpace(binding) || string.IsNullOrEmpty(account.PasswordHash))
            return false;
        try
        {
            var actual = Convert.FromBase64String(binding);
            var expected = Convert.FromBase64String(Create(account, secret));
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}