using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Platinum.Leave.Application.Authorization;

namespace Platinum.Leave.Api.Auth;

/// <summary>One authorization policy per Platinum Leave permission (signed in AND holding the permission).</summary>
internal static class LeavePolicies
{
    public static string For(int permissionId) => $"LeavePermission:{permissionId}";

    /// <summary>Registers a policy for every <see cref="LeavePermissions"/> page constant.</summary>
    public static AuthorizationBuilder AddLeavePermissionPolicies(this AuthorizationBuilder builder)
    {
        foreach (var permissionId in PermissionIds())
        {
            builder.AddPolicy(For(permissionId), policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new LeavePermissionRequirement(permissionId)));
        }

        return builder;
    }

    private static IEnumerable<int> PermissionIds() =>
        typeof(LeavePermissions)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.Name is not nameof(LeavePermissions.FirstId) and not nameof(LeavePermissions.LastId))
            .Select(field => (int)field.GetRawConstantValue()!);
}

internal sealed record LeavePermissionRequirement(int PermissionId) : IAuthorizationRequirement;

/// <summary>
/// The signed-in user's Platinum Leave permissions, read from the EMS role tables and kept for a minute so role changes
/// made in EMS apply quickly without querying on every request. Signing in refreshes them.
/// </summary>
internal sealed class CachedUserPermissions(IUserPermissionReader reader, IMemoryCache cache)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    // Part of every key: ForgetAll moves it on, so every cached entry is missed and read again.
    private static long generation;

    public async Task<IReadOnlySet<int>> GetAsync(int userId, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync(Key(userId), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Lifetime;
            return await reader.GetLeavePermissionsAsync(userId, cancellationToken);
        }) ?? new HashSet<int>();

    public void Forget(int userId) => cache.Remove(Key(userId));

    public Task<bool> IsSuperUserAsync(int userId, CancellationToken cancellationToken) => reader.IsSuperUserAsync(userId, cancellationToken);

    /// <summary>After Leave changes role grants or the Leave Permissions setting, every user's permissions are re-read.</summary>
    public static void ForgetAll() => Interlocked.Increment(ref generation);

    private static string Key(int userId) => $"leave-permissions:{Interlocked.Read(ref generation)}:{userId}";
}

internal sealed class LeavePermissionHandler(CachedUserPermissions permissions) : AuthorizationHandler<LeavePermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, LeavePermissionRequirement requirement)
    {
        if (UserPrincipal.GetUserId(context.User) is int userId
            && (await permissions.GetAsync(userId, CancellationToken.None)).Contains(requirement.PermissionId))
        {
            context.Succeed(requirement);
        }
    }
}
