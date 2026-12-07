using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Assets.Security;

/// <summary>EMS hash.cs compatibility. Verification only; never rewrites hashes.</summary>
public static class LegacyPasswordVerifier
{
    public const int SaltLength = 24;
    public const int HashLength = 24;
    // Reject corrupt/adversarial work factors, rather than blocking a worker indefinitely.
    public const int MaximumIterations = 1_000_000;

    public static bool Verify(string? password, string? stored)
    {
        if (password is null || password.Length > 4096 || stored is null || stored.Length > 100)
            return false;
        var parts = stored.Split(':');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) ||
            iterations is <= 0 or > MaximumIterations ||
            !IsBase64Block(parts[1]) || !IsBase64Block(parts[2]))
            return false;
        byte[]? actual = null;
        byte[]? passwordBytes = null;
        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            if (salt.Length != SaltLength || expected.Length != HashLength)
                return false;
            // Rfc2898DeriveBytes(string, ...) in legacy .NET uses UTF-8, without normalization.
            passwordBytes = Encoding.UTF8.GetBytes(password);
            actual = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, iterations,
                HashAlgorithmName.SHA1, HashLength);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            return false;
        }
        finally
        {
            if (actual is not null) CryptographicOperations.ZeroMemory(actual);
            if (passwordBytes is not null) CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static bool IsBase64Block(string text) =>
        text.Length == 32 && text.All(c =>
            c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/');
}