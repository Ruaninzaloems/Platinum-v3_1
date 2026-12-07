using System.Security.Claims;
using AssetManagement.Services;
using Assets.Authorization;

namespace AssetManagement.Middleware;

public sealed class AuthenticationMiddleware(
    RequestDelegate next,
    ILogger<AuthenticationMiddleware> logger)
{
    private static readonly HashSet<string> PublicPaths =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "/api/auth/status",
            "/api/auth/login",
            "/api/auth/logout"
        };

    public async Task InvokeAsync(HttpContext context, AuthenticationSessionService auth)
    {
        if (HttpMethods.IsOptions(context.Request.Method))
        {
            await next(context);
            return;
        }

        var path = context.Request.Path.Value ?? string.Empty;
        var isPublic = PublicPaths.Contains(path);
        if (isPublic)
        {
            await next(context);
            return;
        }

        AuthenticationConfiguration config;
        try
        {
            config = await auth.GetConfigurationAsync();
        }
        catch (AuthenticationConfigurationException)
        {
            await WriteError(context, StatusCodes.Status503ServiceUnavailable,
                "Authentication configuration is unavailable.");
            return;
        }

        if (!config.Enabled)
        {
            context.Items[AuthenticationMiddlewareKeys.AuthenticationDisabled] = true;
            await next(context);
            return;
        }
        context.Items[AuthenticationMiddlewareKeys.AuthenticationEnabled] = true;

        try
        {
            var internalToken = context.Request.Headers[
                AuthenticationSessionService.InternalAuthHeader].FirstOrDefault();
            if (auth.TryValidateInternalToken(
                    internalToken, context.Connection.RemoteIpAddress, out var internalUser) &&
                internalUser is not null)
            {
                context.Request.Headers["X-User-Id"] = internalUser.Id.ToString();
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, internalUser.Id.ToString()),
                     new Claim(ClaimTypes.Name, internalUser.Username)],
                    "assets-internal"));
                await next(context);
                return;
            }

            context.Request.Cookies.TryGetValue(AuthenticationSessionService.CookieName, out var token);
            var user = await auth.ResolveSessionAsync(token);
            if (user is null)
            {
                await WriteError(context, StatusCodes.Status401Unauthorized,
                    "Authentication is required.");
                return;
            }

            context.Request.Headers["X-User-Id"] = user.Id.ToString();
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                 new Claim(ClaimTypes.Name, user.Username)],
                "assets-session");
            if (user.SuperUser)
                identity.AddClaim(new Claim("assets:superuser", "true"));
            context.User = new ClaimsPrincipal(identity);
            await next(context);
        }
        catch (AuthenticationConfigurationException)
        {
            await WriteError(context, StatusCodes.Status503ServiceUnavailable,
                "Authentication configuration is unavailable.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Authentication middleware failed");
            await WriteError(context, StatusCodes.Status503ServiceUnavailable,
                "Authentication service is unavailable.");
        }
    }

    private static async Task WriteError(HttpContext context, int status, string error)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { error });
    }
}