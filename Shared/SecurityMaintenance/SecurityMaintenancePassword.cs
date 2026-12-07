using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Assets.SecurityMaintenance;

/// <summary>
/// Creates initial credentials in the EMS-compatible PBKDF2-SHA1 format.
/// </summary>
public static class SecurityMaintenancePassword
{
    public const int InitialPasswordIterations = 100_000;

    public static string CreateInitialHash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(24);
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            var hash = Rfc2898DeriveBytes.Pbkdf2(bytes, salt, InitialPasswordIterations,
                HashAlgorithmName.SHA1, 24);
            try
            {
                return $"{InitialPasswordIterations.ToString(CultureInfo.InvariantCulture)}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
            }
            finally { CryptographicOperations.ZeroMemory(hash); }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}