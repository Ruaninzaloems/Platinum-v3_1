using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Platinum.Leave.Application.Authentication;

namespace Platinum.Leave.Infrastructure.Authentication;

/// <summary>
/// Verifies User_UserDetail.Password exactly as EMS does (Sebata.EMS Core/hash.cs, PasswordHash.validatePassword):
/// stored format <c>iterations:Base64(salt):Base64(hash)</c>, PBKDF2-HMAC-SHA1 over the UTF-8 password using the
/// stored iteration count and salt, deriving as many bytes as the stored hash, compared in constant time.
/// EMS writes 1000 iterations with a 24-byte salt and hash.
/// </summary>
/// <remarks>
/// The PBKDF2-HMAC-SHA256 (10,000 iterations) format used by the Platinum V2 Replit application has the same
/// shape, so it cannot be told apart from this one without that application's detection rule. It is not supported
/// until that rule is confirmed; such hashes currently fail verification rather than being guessed at.
/// </remarks>
internal sealed class EmsPasswordVerifier : IPasswordVerifier
{
    // Guards against a corrupt stored value costing unbounded CPU; EMS hashes use 1000.
    private const int MaxIterations = 1_000_000;

    public bool Verify(string password, string storedHash)
    {
        ArgumentNullException.ThrowIfNull(password);

        if (!TryParse(storedHash, out var iterations, out var salt, out var expectedHash))
        {
            return false;
        }

        var actualHash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations,
            HashAlgorithmName.SHA1,
            expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    private static bool TryParse(string? storedHash, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];

        var parts = storedHash?.Split(':');
        if (parts is not { Length: 3 }
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out iterations)
            || iterations is < 1 or > MaxIterations)
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[1]);
            hash = Convert.FromBase64String(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        // EMS would accept any password for an empty stored hash (empty arrays compare equal); never do that.
        return hash.Length > 0;
    }
}
