using Microsoft.AspNetCore.Http;

namespace PlatinumBudget.Api.Services;

/// <summary>
/// Reads the authenticated actor from ASP.NET Core's <see cref="HttpContext.User"/>
/// principal — the identity set by server-side authentication middleware (cookie auth)
/// and not controllable via client-supplied request fields.
///
/// Returns <c>null</c> only when the principal is absent or unauthenticated, which
/// causes endpoints to return HTTP 401.
/// </summary>
public class HttpSessionActorProvider : IActorProvider
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpSessionActorProvider(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc/>
    public string? GetActor()
    {
        var user = _httpContextAccessor.HttpContext?.User;
        return (user?.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(user.Identity.Name))
            ? user.Identity.Name
            : null;
    }
}
