using System.Reflection;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Assets.Authorization;

public sealed record PermissionPolicy(
    IReadOnlyList<PermissionEndpoint> Endpoints,
    IReadOnlyList<PermissionPage> Pages,
    IReadOnlyList<PermissionDefinition> Definitions,
    IReadOnlyList<PermissionProcessAlias>? ProcessAliases = null)
{
    private static readonly Lazy<PermissionPolicy> Embedded = new(LoadEmbedded);

    public static PermissionPolicy Current => Embedded.Value;

    public string? FindEndpointPermission(string method, string? routeTemplate, string provider)
        => FindEndpoint(method, routeTemplate, provider)?.Permission;

    public IReadOnlyList<string> FindAllowedPermissions(string method, string? routeTemplate, string provider)
    {
        var endpoint = FindEndpoint(method, routeTemplate, provider);
        return endpoint is null
            ? Array.Empty<string>()
            : new[] { endpoint.Permission }.Concat(endpoint.Alternatives ?? [])
                .Distinct(StringComparer.Ordinal).ToArray();
    }

    private PermissionEndpoint? FindEndpoint(string method, string? routeTemplate, string provider)
    {
        if (string.IsNullOrWhiteSpace(routeTemplate)) return null;
        var normalized = NormalizeRoute(routeTemplate);
        return Endpoints.FirstOrDefault(endpoint =>
            string.Equals(endpoint.Method, method, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(endpoint.Provider, provider, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(NormalizeRoute(endpoint.Route), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public string? FindProcessPermission(string family, string? processType, string action)
    {
        if (string.IsNullOrWhiteSpace(processType) || string.IsNullOrWhiteSpace(action))
            return null;
        var prefixes = family switch
        {
            "workflow" => new[] { "PAM.WORKFLOWS.WORKFLOW_" },
            "bulk" => new[] { "PAM.BULK_UPLOAD.BULK_", "PAM.BULK_UPLOAD." },
            _ => Array.Empty<string>()
        };
        if (prefixes.Length == 0) return null;

        var typeToken = NormalizePermissionToken(processType);
        if (family == "workflow" && typeToken == "DEPRECIATION")
            typeToken = "DEPRECIATIONRUN"; // Persisted legacy workflow entity_type.
        if (family == "bulk")
        {
            if (typeToken.StartsWith("BULK", StringComparison.Ordinal))
                typeToken = typeToken["BULK".Length..];
            if (typeToken == "ASSETTRANSFER" &&
                action.Trim().Equals("REVERSE", StringComparison.OrdinalIgnoreCase))
                typeToken = "TRANSFER";
        }
        var operation = action.Trim().ToUpperInvariant();
        var candidates = Definitions.Select(definition => definition.Name)
            .Where(name => prefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)) &&
                           name.EndsWith("." + operation, StringComparison.Ordinal) &&
                           !name.Split('.')[2].StartsWith("API_", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal);
        var match = candidates.FirstOrDefault(name =>
        {
            var prefix = prefixes.First(candidate => name.StartsWith(candidate, StringComparison.Ordinal));
            var candidateType = NormalizePermissionToken(name[prefix.Length..name.LastIndexOf('.')]);
            if (family == "bulk" && candidateType.StartsWith("BULK", StringComparison.Ordinal))
                candidateType = candidateType["BULK".Length..];
            return candidateType == typeToken;
        });
        if (match is null && family == "workflow" && typeToken == "ASSETTRANSFER")
        {
            match = candidates.FirstOrDefault(name =>
                NormalizePermissionToken(name[prefixes[0].Length..name.LastIndexOf('.')]) == "TRANSFER");
        }
        return match;
    }

    public IReadOnlyList<string> FindProcessPermissions(string family, string? processType, string action)
    {
        var names = new List<string>();
        var canonical = FindProcessPermission(family, processType, action);
        if (canonical is not null) names.Add(canonical);
        if (string.IsNullOrWhiteSpace(processType) || string.IsNullOrWhiteSpace(action))
            return names.Distinct(StringComparer.Ordinal).ToArray();

        var typeToken = NormalizePermissionToken(processType);
        if (family == "workflow" && typeToken == "DEPRECIATION")
            typeToken = "DEPRECIATIONRUN";
        if (family == "bulk" && typeToken.StartsWith("BULK", StringComparison.Ordinal))
            typeToken = typeToken["BULK".Length..];
        var operation = action.Trim().ToUpperInvariant();
        names.AddRange((ProcessAliases ?? []).Where(alias =>
                string.Equals(alias.Family, family, StringComparison.Ordinal) &&
                NormalizePermissionToken(alias.ProcessType) == typeToken &&
                string.Equals(alias.Action, operation, StringComparison.Ordinal))
            .Select(alias => alias.Permission));
        return names.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string NormalizePermissionToken(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static string NormalizeRoute(string route)
    {
        var value = route.Trim().Trim('/');
        if (value.StartsWith("api/", StringComparison.OrdinalIgnoreCase))
            value = value[4..];
        else if (value.StartsWith("mssql-api/", StringComparison.OrdinalIgnoreCase))
            value = value[10..];

        var segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => segment.StartsWith('{') && segment.EndsWith('}')
                ? "{id}"
                : segment);
        return string.Join('/', segments);
    }

    private static PermissionPolicy LoadEmbedded()
    {
        var assembly = typeof(PermissionPolicy).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith("permission-policy.json", StringComparison.OrdinalIgnoreCase));
        if (resource is null)
            throw new InvalidOperationException("Embedded authorization policy permission-policy.json is missing.");
        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException("Embedded authorization policy could not be opened.");
        var policy = JsonSerializer.Deserialize<PermissionPolicy>(stream,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (policy is null || policy.Endpoints is null || policy.Pages is null ||
            policy.Definitions is null || policy.Endpoints.Any(x =>
                string.IsNullOrWhiteSpace(x.Method) || string.IsNullOrWhiteSpace(x.Route) ||
                string.IsNullOrWhiteSpace(x.Permission) ||
                x.Provider is not ("postgresql" or "sqlserver")))
            throw new InvalidOperationException("Embedded authorization policy is malformed.");
        var permissionNames = policy.Definitions.Select(x => x.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (policy.Endpoints.Any(x => !permissionNames.Contains(x.Permission) ||
            (x.Alternatives ?? []).Any(alternative => !permissionNames.Contains(alternative))) ||
            policy.Pages.Any(page => !permissionNames.Contains(page.Permission) ||
                (page.Alternatives ?? []).Any(alternative => !permissionNames.Contains(alternative))) ||
            (policy.ProcessAliases ?? []).Any(alias => !permissionNames.Contains(alias.Permission)))
            throw new InvalidOperationException("A policy binding references an undefined application permission.");
        var duplicate = policy.Endpoints.GroupBy(x =>
                $"{x.Provider}|{x.Method.ToUpperInvariant()}|{NormalizeRoute(x.Route)}",
                StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Select(x => x.Permission)
                .Distinct(StringComparer.Ordinal).Count() != 1);
        if (duplicate is not null)
            throw new InvalidOperationException(
                $"Authorization policy contains conflicting mappings for endpoint {duplicate.Key}.");
        return policy;
    }
}

public sealed record PermissionEndpoint(
    string Method, string Route, string Permission, string Provider,
    IReadOnlyList<string>? Alternatives = null);
public sealed record PermissionPage(
    string Route, string Permission, string? Page = null, string? Area = null,
    string? Level = null, string? Action = null, bool? Baseline = null,
    IReadOnlyList<string>? Alternatives = null);
public sealed record PermissionDefinition(
    string Name, string Description, string? Page = null, string? Area = null,
    string? Level = null, string? Action = null, bool? Baseline = null);
public sealed record PermissionProcessAlias(
    string Family, string ProcessType, string Action, string Permission,
    IReadOnlyList<string> Routes);

public sealed class PermissionAuthorizationService(
    Func<System.Data.Common.DbConnection> createConnection,
    bool sqlServer,
    string? databaseScope = null)
{
    public string Provider => sqlServer ? "sqlserver" : "postgresql";
    public string DatabaseScope { get; } = databaseScope ?? (sqlServer ? "sqlserver" : "postgresql");

    public async Task<IReadOnlySet<string>> GetEffectivePermissionsAsync(int userId)
    {
        var policy = PermissionPolicy.Current;
        var names = policy.Definitions.Select(x => x.Name)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0) return new HashSet<string>(StringComparer.Ordinal);

        var userRoles = sqlServer ? "[dbo].[User_UserRoles]" : "public.\"User_UserRoles\"";
        var roles = sqlServer ? "[dbo].[Sys_RoleName]" : "public.\"Sys_RoleName\"";
        var rolePermissions = sqlServer ? "[dbo].[Sys_RolePermission]" : "public.\"Sys_RolePermission\"";
        var permissions = sqlServer ? "[dbo].[Sys_Permission]" : "public.\"Sys_Permission\"";
        var sql = $"""
            SELECT DISTINCT p."PermissionName" AS "Name"
            FROM {userRoles} ur
            JOIN {roles} r ON r."Role_ID" = ur."RoleID" AND COALESCE(r."Enabled", 0) = 1
            JOIN {rolePermissions} rp ON rp."RoleID" = r."Role_ID"
            JOIN {permissions} p ON p."Permission_ID" = rp."PermissionID"
            WHERE ur."UserID" = @UserId
              AND p."ModuleID" = 8
              AND COALESCE(p."Enabled", 0) = 1
              AND (ur."DelegationStart" IS NULL OR ur."DelegationStart" <= @Now)
              AND (ur."DelegationExpiry" IS NULL OR ur."DelegationExpiry" >= @Now)
              AND p."PermissionName" IN @Names
            """;
        // SQL Server uses bit and PostgreSQL uses boolean; comparing via COALESCE(value, 0)
        // isn't valid for PostgreSQL boolean columns.
        if (!sqlServer)
            sql = sql.Replace("COALESCE(r.\"Enabled\", 0) = 1", "r.\"Enabled\" = TRUE")
                .Replace("COALESCE(p.\"Enabled\", 0) = 1", "p.\"Enabled\" = TRUE")
                // Npgsql natively binds string[] as text[]; Dapper does not
                // expand that array into an IN list on this provider.
                .Replace("p.\"PermissionName\" IN @Names", "p.\"PermissionName\" = ANY(@Names)");
        using var connection = createConnection();
        var rows = await connection.QueryAsync<string>(sql, new
        {
            UserId = userId,
            Now = DateTime.Now,
            Names = names
        });
        var allowed = new HashSet<string>(names, StringComparer.Ordinal);
        return rows.Where(allowed.Contains).ToHashSet(StringComparer.Ordinal);
    }

    public async Task<bool> HasPermissionAsync(int userId, string permission) =>
        PermissionPolicy.Current.Definitions.Any(definition =>
            string.Equals(definition.Name, permission, StringComparison.Ordinal)) &&
        (await GetEffectivePermissionsAsync(userId)).Contains(permission);
}

public sealed class PermissionAuthorizationMiddleware(
    RequestDelegate next,
    ILogger<PermissionAuthorizationMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, PermissionAuthorizationService permissions)
    {
        if (HttpMethods.IsOptions(context.Request.Method) ||
            context.Items[AuthenticationMiddlewareKeys.AuthenticationDisabled] is true ||
            IsAuthInfrastructurePath(context.Request.Path))
        {
            await next(context);
            return;
        }

        var endpoint = context.GetEndpoint();
        if (endpoint is not RouteEndpoint routeEndpoint)
        {
            await next(context);
            return;
        }

        if (context.User.Identity?.AuthenticationType == "assets-internal")
        {
            await next(context);
            return;
        }

        var principal = context.User;
        if (principal.Identity?.IsAuthenticated != true)
        {
            await Deny(context, StatusCodes.Status401Unauthorized, "Authentication is required.");
            return;
        }
        try
        {
            var id = principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (!int.TryParse(id, out var userId) || userId <= 0)
            {
                await Deny(context, StatusCodes.Status401Unauthorized, "Authentication is required.");
                return;
            }
            var cookie = context.Request.Cookies["assets_session"] ?? string.Empty;
            var store = context.RequestServices.GetRequiredService<PermissionSessionSnapshotStore>();
            var snapshotStatus = store.GetForRequest(context, cookie, userId, permissions.Provider,
                permissions.DatabaseScope, out var snapshot);
            if (snapshotStatus != PermissionSnapshotLookupStatus.Found)
            {
                await Deny(context, StatusCodes.Status409Conflict,
                    "A valid tab permission session is required.",
                    snapshotStatus == PermissionSnapshotLookupStatus.Required
                        ? "permission_session_required"
                        : "permission_session_lost");
                return;
            }
            if (snapshot!.SuperUser)
            {
                await next(context);
                return;
            }

            var route = routeEndpoint.RoutePattern.RawText;
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods
                ?? [context.Request.Method];
            IReadOnlyList<string> allowedPermissions = methods.Contains(context.Request.Method, StringComparer.OrdinalIgnoreCase)
                ? PermissionPolicy.Current.FindAllowedPermissions(
                    context.Request.Method, route, permissions.Provider)
                : Array.Empty<string>();
            if (allowedPermissions.Count == 0)
            {
                await Deny(context, StatusCodes.Status403Forbidden,
                    "This endpoint has no application permission policy.");
                return;
            }

            if (IsProcessScopedEndpoint(methods, route))
            {
                // The controller resolves the process type from its persisted row before it
                // mutates state, then applies the type-specific workflow/bulk grant.
                await next(context);
                return;
            }
            var grants = snapshot.Permissions;
            if (!allowedPermissions.Any(grants.Contains))
            {
                await Deny(context, StatusCodes.Status403Forbidden, "The required application permission is not assigned.");
                return;
            }
            await next(context);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Application permission authorization failed.");
            await Deny(context, StatusCodes.Status503ServiceUnavailable,
                "Application permissions could not be loaded.");
        }
    }

    private static bool IsProcessScopedEndpoint(IEnumerable<string> methods, string? routeTemplate)
    {
        var route = PermissionPolicy.NormalizeRoute(routeTemplate ?? "");
        var methodSet = methods.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if ((route is "workflows/pending" or "workflows/instance/{id}") && methodSet.Contains("GET"))
            return true;
        if (route is "workflows/initiate" or "workflows/submit/{id}" or "workflows/action/{id}")
            return methodSet.Contains("POST");
        if (route is "bulk-transactions/preview" or "bulk-transactions/upload" or
            "bulk-transactions/run")
            return methodSet.Contains("POST");
        if (route == "bulk-transactions/template/{id}" && methodSet.Contains("GET"))
            return true;
        return route is "bulk-transactions/jobs/{id}/approve" or
                "bulk-transactions/jobs/{id}/reject" or
                "bulk-transactions/jobs/{id}/retry-errors" &&
            methodSet.Contains("POST");
    }

    private static bool IsAuthInfrastructurePath(PathString path)
    {
        var value = PermissionPolicy.NormalizeRoute(path.Value ?? "");
        return value.Equals("auth/status", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("auth/login", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("auth/logout", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("auth/me", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("auth/permissions", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Deny(HttpContext context, int status, string error, string? code = null)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        if (code is null)
            await context.Response.WriteAsJsonAsync(new { error });
        else
            await context.Response.WriteAsJsonAsync(new { error, code });
    }
}

public static class ProcessPermissionAuthorization
{
    public static bool HasPermissionBypass(HttpContext context) =>
        context.Items[AuthenticationMiddlewareKeys.AuthenticationDisabled] is true ||
        context.User.Identity?.AuthenticationType == "assets-internal" ||
        TryGetSnapshot(context, out var snapshot) && snapshot!.SuperUser;

    public static async Task<bool> HasMonthlyClosePermissionAsync(
        HttpContext context, PermissionAuthorizationService authorization) =>
        await HasNamedPermissionAsync(context, authorization,
            "PAM.ADMINISTRATION.PERIOD_CONTROLS.CLOSE") ||
        await HasNamedPermissionAsync(context, authorization,
            "PAM.ADMINISTRATION.API_MONTHLY_APPROVAL.APPROVE");

    public static Task<bool> HasNamedPermissionAsync(
        HttpContext context,
        PermissionAuthorizationService authorization,
        string permission)
    {
        if (context.Items[AuthenticationMiddlewareKeys.AuthenticationDisabled] is true ||
            context.User.Identity?.AuthenticationType == "assets-internal")
            return Task.FromResult(true);
        if (!TryGetSnapshot(context, out var snapshot))
            return Task.FromResult(false);
        return Task.FromResult(snapshot!.SuperUser || snapshot.Permissions.Contains(permission));
    }

    public static async Task<bool> IsAllowedAsync(
        HttpContext context,
        PermissionAuthorizationService authorization,
        string family,
        string processType,
        string action)
    {
        var permissions = PermissionPolicy.Current.FindProcessPermissions(family, processType, action);
        return permissions.Count > 0 &&
               await HasAnyNamedPermissionAsync(context, authorization, permissions);
    }

    private static Task<bool> HasAnyNamedPermissionAsync(
        HttpContext context,
        PermissionAuthorizationService authorization,
        IReadOnlyList<string> permissions)
    {
        if (context.Items[AuthenticationMiddlewareKeys.AuthenticationDisabled] is true ||
            context.User.Identity?.AuthenticationType == "assets-internal")
            return Task.FromResult(true);
        if (!TryGetSnapshot(context, out var snapshot))
            return Task.FromResult(false);
        return Task.FromResult(snapshot!.SuperUser || permissions.Any(snapshot.Permissions.Contains));
    }

    private static bool TryGetSnapshot(HttpContext context, out PermissionSessionSnapshot? snapshot)
    {
        snapshot = context.Items.TryGetValue(PermissionSessionSnapshotStore.SnapshotItemKey, out var value)
            ? value as PermissionSessionSnapshot
            : null;
        return snapshot is not null;
    }
}

public static class AuthenticationMiddlewareKeys
{
    public const string AuthenticationDisabled = "Assets.AuthenticationDisabled";
    public const string AuthenticationEnabled = "Assets.AuthenticationEnabled";
}