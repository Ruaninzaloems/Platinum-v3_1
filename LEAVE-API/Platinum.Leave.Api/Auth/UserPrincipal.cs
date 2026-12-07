using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Platinum.Leave.Application.Authentication;

namespace Platinum.Leave.Api.Auth;

/// <summary>
/// The claims carried in the session cookie. This is the single place the signed-in identity is shaped, so roles
/// and permissions (User_UserRoles → Sys_RoleName → Sys_RolePermission → Sys_Permission) can be added here later.
/// </summary>
internal static class UserPrincipal
{
    /// <summary>When the user signed in (Unix seconds); used to enforce the absolute session lifetime.</summary>
    public const string SignedInAtClaim = "platinum:signed_in_at";

    public static ClaimsPrincipal Create(AuthenticatedUser user, DateTimeOffset signedInAt)
    {
        ArgumentNullException.ThrowIfNull(user);

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString(CultureInfo.InvariantCulture)),
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.GivenName, user.FirstName),
                new Claim(ClaimTypes.Surname, user.LastName),
                new Claim(SignedInAtClaim, signedInAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            ],
            CookieAuthenticationDefaults.AuthenticationScheme,
            ClaimTypes.Name,
            ClaimTypes.Role);

        return new ClaimsPrincipal(identity);
    }

    /// <summary>User_UserDetail.User_ID from a validated session, or null when not signed in.</summary>
    public static int? GetUserId(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true
        && int.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            ? userId
            : null;

    public static DateTimeOffset? GetSignedInAt(ClaimsPrincipal principal) =>
        long.TryParse(principal.FindFirstValue(SignedInAtClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
}
