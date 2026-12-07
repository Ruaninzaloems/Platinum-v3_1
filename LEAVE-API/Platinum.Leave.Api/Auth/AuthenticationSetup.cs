using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authentication;

namespace Platinum.Leave.Api.Auth;

/// <summary>
/// Cookie session authentication against User_UserDetail:
/// <list type="bullet">
/// <item>HttpOnly, SameSite=Strict session cookie, Secure (HTTPS-only) outside local development; 30-minute idle timeout, 8-hour absolute lifetime.</item>
/// <item>Every endpoint requires a signed-in user unless it opts out with AllowAnonymous.</item>
/// <item>Every state-changing /api request must carry the X-XSRF-TOKEN header (Angular's built-in XSRF support).</item>
/// <item>Login attempts are rate-limited per client IP.</item>
/// </list>
/// </summary>
internal static class AuthenticationSetup
{
    public const string SessionCookieName = "PlatinumLeave.Session";
    public const string XsrfCookieName = "XSRF-TOKEN";
    public const string XsrfHeaderName = "X-XSRF-TOKEN";
    public const string LoginRateLimitPolicy = "login";

    public static IServiceCollection AddPlatinumAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Cookies are HTTPS-only everywhere except local development, where the Angular dev server proxies the
        // API over plain http://localhost. Any other environment must be served over HTTPS.
        var securePolicy = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;

        services.AddOptions<SessionOptions>()
            .Bind(configuration.GetSection(SessionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, ClaimsCurrentUser>();
        services.AddScoped<LoginService>();

        // --- MONOREPO-ONLY ADAPTATION: additive JWT bearer scheme ---
        // The shell's POS login issues a global JWT (shared PLATINUM_JWT_SECRET, issuer PlatinumPOS,
        // audience Platinum-Suite). When a request carries a Bearer token, JWT is used instead of
        // the cookie scheme. The OnTokenValidated event resolves the JWT's sub/name claims to
        // User_UserDetail.User_ID and builds the same ClaimsPrincipal the cookie login builds,
        // so ClaimsCurrentUser and LeavePermissionHandler work unchanged.
        // The cookie scheme is kept registered but not used by the shell.

        var jwtKey = Environment.GetEnvironmentVariable("PLATINUM_JWT_SECRET")
            ?? configuration["Jwt:Key"]
            ?? (environment.IsDevelopment()
                ? "platinum-local-dev-jwt-secret-change-in-production"
                : Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48)));

        services.AddAuthentication(options =>
            {
                // Default scheme is cookie; ForwardDefaultSelector routes to JWT when a Bearer token is present.
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddCookie()
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = "PlatinumPOS",
                    ValidAudience = "Platinum-Suite",
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        // Resolve the JWT's identity to a Leave ClaimsPrincipal with the same claims
                        // the cookie login builds (NameIdentifier = User_ID), so ClaimsCurrentUser and
                        // LeavePermissionHandler work unchanged.
                        // POS-API puts the username in "name" and the issuing database's user ID in "sub"
                        // (POS-API/ems-jwt.ts). Only the username is trusted here: the token MUST be rejected
                        // when it does not match a user in THIS database. Otherwise the token's own claims
                        // survive, and "sub" (mapped to NameIdentifier) would be read as a local User_ID.
                        var name = context.Principal?.FindFirstValue("name")
                                   ?? context.Principal?.Identity?.Name;
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            context.Fail("The token has no user name.");
                            return;
                        }

                        // IUserCredentialStore.FindByUserNameAsync matches EMS's case-insensitive rules.
                        var store = context.HttpContext.RequestServices.GetRequiredService<IUserCredentialStore>();
                        var user = await store.FindByUserNameAsync(name, context.HttpContext.RequestAborted);
                        if (user is null)
                        {
                            context.Fail("The token's user does not exist in the Leave database.");
                            return;
                        }

                        // Build the same ClaimsPrincipal shape as UserPrincipal.Create.
                        var identity = new ClaimsIdentity(
                        [
                            new Claim(ClaimTypes.NameIdentifier, user.UserId.ToString(CultureInfo.InvariantCulture)),
                            new Claim(ClaimTypes.Name, user.UserName),
                            new Claim(ClaimTypes.GivenName, user.FirstName),
                            new Claim(ClaimTypes.Surname, user.LastName),
                        ],
                        JwtBearerDefaults.AuthenticationScheme,
                        ClaimTypes.Name,
                        ClaimTypes.Role);

                        context.Principal = new ClaimsPrincipal(identity);
                    },
                };
            });

        // Forward to JWT when a Bearer token is present; otherwise use cookie.
        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure(options =>
            {
                options.ForwardDefaultSelector = context =>
                {
                    var auth = context.Request.Headers.Authorization.ToString();
                    return auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                        ? JwtBearerDefaults.AuthenticationScheme
                        : null;
                };
            });

        services.AddOptions<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme)
            .Configure<IOptions<SessionOptions>, TimeProvider>((cookie, session, timeProvider) =>
            {
                cookie.Cookie.Name = SessionCookieName;
                cookie.Cookie.HttpOnly = true;
                cookie.Cookie.SecurePolicy = securePolicy;
                cookie.Cookie.SameSite = SameSiteMode.Strict;
                cookie.Cookie.Path = "/";
                cookie.ExpireTimeSpan = session.Value.IdleTimeout;
                cookie.SlidingExpiration = false; // renewed on every request instead, for an exact idle timeout
                cookie.TimeProvider = timeProvider;
                cookie.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = context => ValidateSessionAsync(context, session.Value, timeProvider),
                    // An API: report 401/403 rather than redirecting to a login page.
                    OnRedirectToLogin = context => WriteStatusAsync(context, StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = context => WriteStatusAsync(context, StatusCodes.Status403Forbidden),
                };
            });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddLeavePermissionPolicies();
        services.AddMemoryCache();
        services.AddScoped<CachedUserPermissions>();
        services.AddScoped<IAuthorizationHandler, LeavePermissionHandler>();

        services.AddAntiforgery(options =>
        {
            options.HeaderName = XsrfHeaderName;
            options.Cookie.Name = "PlatinumLeave.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = securePolicy;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginRateLimitPolicy, context =>
            {
                var permitsPerMinute = context.RequestServices.GetRequiredService<IOptions<SessionOptions>>().Value.LoginAttemptsPerMinute;
                return RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = permitsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    });
            });
        });

        return services;
    }

    public static WebApplication UsePlatinumAuthentication(this WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.Use(ValidateAntiforgeryAsync);
        return app;
    }

    /// <summary>
    /// Issues a fresh XSRF token for the current identity (tokens are bound to the signed-in user, so this must be
    /// called again after login and logout). Angular reads the cookie and echoes it in the X-XSRF-TOKEN header.
    /// </summary>
    public static void IssueXsrfToken(HttpContext context)
    {
        var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
        var securePolicy = context.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie.SecurePolicy;
        var tokens = antiforgery.GetAndStoreTokens(context);
        context.Response.Cookies.Append(XsrfCookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,
            Secure = securePolicy == CookieSecurePolicy.Always || context.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/",
        });
    }

    private static async Task ValidateSessionAsync(CookieValidatePrincipalContext context, SessionOptions session, TimeProvider timeProvider)
    {
        var signedInAt = context.Principal is null ? null : UserPrincipal.GetSignedInAt(context.Principal);
        if (signedInAt is null || timeProvider.GetUtcNow() - signedInAt.Value >= session.AbsoluteLifetime)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // Any authenticated request restarts the idle timer.
        context.ShouldRenew = true;
    }

    private static Task WriteStatusAsync(RedirectContext<CookieAuthenticationOptions> context, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        return Task.CompletedTask;
    }

    private static async Task ValidateAntiforgeryAsync(HttpContext context, RequestDelegate next)
    {
        // MONOREPO-ONLY: skip antiforgery for JWT-authenticated requests (the shell sends Bearer tokens, not XSRF cookies).
        var isJwtAuth = context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);

        if (!isJwtAuth && context.Request.Path.StartsWithSegments("/api") && !IsSafeMethod(context.Request.Method))
        {
            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                await Results.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Invalid or missing anti-forgery token.",
                        detail: "Reload the page and try again.")
                    .ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}
