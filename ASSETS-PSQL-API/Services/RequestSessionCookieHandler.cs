using Assets.Authorization;
using System.Text.Json;

namespace AssetManagement.Services;

/// <summary>
/// Propagates only the already-validated session cookie, or a short-lived
/// loopback internal token for background work, to explicitly configured
/// internal API authorities.
/// </summary>
public sealed class RequestSessionCookieHandler(
    IHttpContextAccessor httpContextAccessor,
    IConfiguration configuration,
    AuthenticationSessionService authentication,
    PermissionBackendSessionRelayStore relays) : DelegatingHandler
{
    private static readonly Uri InternalApiBaseAddress = new("http://localhost:3000");
    private static readonly HttpClient BootstrapClient = new();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var context = httpContextAccessor.HttpContext;
        var identity = context?.User?.Identity;
        var requestUri = request.RequestUri;
        request.Headers.Remove(AuthenticationSessionService.InternalAuthHeader);
        if (requestUri is not null && IsAllowedApiAuthority(requestUri))
        {
            request.Headers.Remove("Cookie");
            if (context is not null &&
            identity?.IsAuthenticated == true &&
            string.Equals(identity.AuthenticationType, "assets-session",
                StringComparison.Ordinal) &&
            context.Request.Cookies.TryGetValue(
                AuthenticationSessionService.CookieName, out var sessionCookie) &&
            !string.IsNullOrWhiteSpace(sessionCookie))
            {
                request.Headers.TryAddWithoutValidation(
                    "Cookie",
                    $"{AuthenticationSessionService.CookieName}={sessionCookie}");
                var tabId = context.Request.Headers[PermissionSessionSnapshotStore.TabHeader]
                    .FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(tabId))
                    request.Headers.TryAddWithoutValidation(PermissionSessionSnapshotStore.TabHeader, tabId);
                var configuredMssql = new Uri(
                    configuration["MssqlApi:BaseUrl"] ?? "http://localhost:3001");
                if (SameAuthority(requestUri!, configuredMssql))
                {
                    request.Headers.Remove(PermissionSessionSnapshotStore.SessionHeader);
                    var parentSession = context.Request.Headers[
                        PermissionSessionSnapshotStore.SessionHeader].FirstOrDefault();
                    var backendSession = string.IsNullOrWhiteSpace(tabId) ||
                                         string.IsNullOrWhiteSpace(parentSession)
                        ? null
                        : await relays.GetOrCreateAsync(sessionCookie, tabId, parentSession,
                            requestUri!.GetLeftPart(UriPartial.Authority),
                            () => BootstrapMssqlSessionAsync(
                                requestUri, sessionCookie, tabId, cancellationToken));
                    if (!string.IsNullOrWhiteSpace(backendSession))
                        request.Headers.TryAddWithoutValidation(
                            PermissionSessionSnapshotStore.SessionHeader, backendSession);
                }
                else if (context.Request.Headers.TryGetValue(
                             PermissionSessionSnapshotStore.SessionHeader, out var sessionHeader))
                {
                    request.Headers.TryAddWithoutValidation(
                        PermissionSessionSnapshotStore.SessionHeader, sessionHeader.ToString());
                }
            }
            else
            {
                // A human identity with missing cookie state must never be
                // substituted with the internal administrator identity.
                if (identity?.IsAuthenticated != true ||
                    !string.Equals(identity.AuthenticationType, "assets-session", StringComparison.Ordinal))
                {
                    try
                    {
                        request.Headers.TryAddWithoutValidation(
                            AuthenticationSessionService.InternalAuthHeader,
                            CreateInternalToken());
                    }
                    catch (AuthenticationConfigurationException)
                    {
                        // Preserve disabled-mode behavior when no signing secret is
                        // configured; an enabled target will reject the request.
                    }
                }
            }
        }

        return await base.SendAsync(request, cancellationToken);
    }

    private static async Task<string?> BootstrapMssqlSessionAsync(
        Uri requestUri, string cookie, string? tabId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(tabId) || !Guid.TryParseExact(tabId, "D", out _))
            return null;
        var bootstrapUri = new Uri(
            requestUri.GetLeftPart(UriPartial.Authority) + "/api/auth/permissions");
        using var bootstrap = new HttpRequestMessage(HttpMethod.Get, bootstrapUri);
        bootstrap.Headers.TryAddWithoutValidation("Cookie",
            $"{AuthenticationSessionService.CookieName}={cookie}");
        bootstrap.Headers.TryAddWithoutValidation(PermissionSessionSnapshotStore.TabHeader, tabId);
        using var response = await BootstrapClient.SendAsync(bootstrap, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        // Disabled login is independently server-confirmed on the target. Keep
        // a marker so a later enabled target rejects, rather than re-bootstrap.
        if (document.RootElement.TryGetProperty("authenticationEnabled", out var enabled) &&
            enabled.ValueKind == JsonValueKind.False)
            return "authentication-disabled";
        return document.RootElement.TryGetProperty("sessionToken", out var token) &&
               token.ValueKind == JsonValueKind.String
            ? token.GetString()
            : null;
    }

    private string CreateInternalToken() =>
        authentication.CreateInternalToken();

    private bool IsAllowedApiAuthority(Uri requestUri)
    {
        var configuredMssql = new Uri(
            configuration["MssqlApi:BaseUrl"] ?? "http://localhost:3001");
        return SameAuthority(requestUri, InternalApiBaseAddress) ||
               SameAuthority(requestUri, configuredMssql);
    }

    private static bool SameAuthority(Uri candidate, Uri allowed) =>
        string.Equals(candidate.Scheme, allowed.Scheme,
            StringComparison.OrdinalIgnoreCase) &&
        string.Equals(candidate.Host, allowed.Host,
            StringComparison.OrdinalIgnoreCase) &&
        candidate.Port == allowed.Port;
}