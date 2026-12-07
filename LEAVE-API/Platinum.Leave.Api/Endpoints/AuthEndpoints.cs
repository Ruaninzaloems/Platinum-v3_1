using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Authentication;

namespace Platinum.Leave.Api.Endpoints;

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/auth").WithTags("Authentication").AllowAnonymous();

        // Called on app start and by the login page: reports who is signed in and issues the XSRF token.
        group.MapGet("/session", async (HttpContext context, CachedUserPermissions permissions, ConfiguredDatabase database, CancellationToken cancellationToken) =>
            {
                AuthenticationSetup.IssueXsrfToken(context);
                return TypedResults.Ok(await SessionResponse.FromAsync(context.User, permissions, database, cancellationToken));
            })
            .WithName("GetSession");

        group.MapPost("/login", async Task<IResult> (
                LoginRequest request,
                LoginService loginService,
                TimeProvider timeProvider,
                CachedUserPermissions permissions,
                ConfiguredDatabase database,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                var user = await loginService.AuthenticateAsync(request.UserName, request.Password, cancellationToken);
                if (user is null)
                {
                    return TypedResults.Problem(
                        statusCode: StatusCodes.Status401Unauthorized,
                        title: "Invalid username or password.");
                }

                var principal = UserPrincipal.Create(user, timeProvider.GetUtcNow());
                await context.SignInAsync(
                    CookieAuthenticationDefaults.AuthenticationScheme,
                    principal,
                    new AuthenticationProperties { IsPersistent = false, AllowRefresh = true });

                context.User = principal;
                AuthenticationSetup.IssueXsrfToken(context);
                permissions.Forget(user.UserId);   // signing in picks up role changes made in EMS straight away
                return TypedResults.Ok(await SessionResponse.FromAsync(principal, permissions, database, cancellationToken));
            })
            .RequireRateLimiting(AuthenticationSetup.LoginRateLimitPolicy)
            .WithName("Login");

        group.MapPost("/logout", async (HttpContext context) =>
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                context.User = new ClaimsPrincipal(new ClaimsIdentity());
                AuthenticationSetup.IssueXsrfToken(context);
                return TypedResults.NoContent();
            })
            .WithName("Logout");

        return endpoints;
    }
}

internal sealed record LoginRequest(string? UserName, string? Password);

/// <param name="IsSuperUser">EMS superuser: every page is open (shown as a badge next to the name).</param>
internal sealed record SessionUser(int UserId, string UserName, string FirstName, string LastName, string DisplayName, bool IsSuperUser = false);

/// <param name="Permissions">The Platinum Leave permission IDs (Sys_Permission 3300-3399) the user holds, ascending.</param>
/// <param name="Database">The configured database name, shown on the login page; null when it cannot be read.</param>
/// <param name="Version">The API build, e.g. "20261120.2 (311481c)", shown on the login page.</param>
internal sealed record SessionResponse(bool Authenticated, SessionUser? User, IReadOnlyList<int> Permissions, string? Database = null, string? Version = null)
{
    public static async Task<SessionResponse> FromAsync(
        ClaimsPrincipal principal,
        CachedUserPermissions permissions,
        ConfiguredDatabase database,
        CancellationToken cancellationToken)
    {
        if (UserPrincipal.GetUserId(principal) is not int userId)
        {
            return new SessionResponse(false, null, [], database.Name, ApplicationVersion.Display);
        }

        var firstName = principal.FindFirstValue(ClaimTypes.GivenName) ?? string.Empty;
        var lastName = principal.FindFirstValue(ClaimTypes.Surname) ?? string.Empty;
        var user = new SessionUser(userId, principal.Identity?.Name ?? string.Empty, firstName, lastName, $"{firstName} {lastName}".Trim(),
            await permissions.IsSuperUserAsync(userId, cancellationToken));
        return new SessionResponse(true, user, [.. (await permissions.GetAsync(userId, cancellationToken)).Order()], database.Name, ApplicationVersion.Display);
    }
}
