using Platinum.Leave.Application.Abstractions;

namespace Platinum.Leave.Api.Auth;

/// <summary>
/// The signed-in user, taken only from the validated session cookie — never from a value the client sends.
/// </summary>
internal sealed class ClaimsCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    public int UserId =>
        httpContextAccessor.HttpContext?.User is { } principal && UserPrincipal.GetUserId(principal) is int userId
            ? userId
            : throw new InvalidOperationException("No signed-in user. Endpoints that record the user must require authentication.");
}
