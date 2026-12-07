using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Permissions;

namespace Platinum.Leave.Application.Permissions;

/// <summary>An EMS role (dbo.Sys_RoleName) with the Platinum Leave permissions it holds and how many users have it.</summary>
public sealed record RoleGrants(int RoleId, string Description, bool Enabled, int UserCount, IReadOnlySet<int> Granted);

/// <summary>A Platinum Leave permission (dbo.Sys_Permission 3300-3399).</summary>
public sealed record LeavePermissionInfo(int Id, string Name, string? Description, bool Enabled);

/// <summary>A user holding a role (dbo.User_UserRoles), with the delegation period when the role was delegated.</summary>
public sealed record RoleMember(int UserId, string UserName, string DisplayName, DateTime? DelegationStart, DateTime? DelegationExpiry);

/// <summary>
/// The EMS role tables as Platinum Leave maintains them. Only dbo.Sys_RolePermission rows for permissions 3300-3399
/// are ever inserted or deleted; roles, users and user-role links are read only.
/// </summary>
public interface ILeaveRolePermissionRepository
{
    Task<IReadOnlyList<LeavePermissionInfo>> GetPermissionsAsync(CancellationToken cancellationToken);

    /// <summary>Every role, with its Leave grants and user count.</summary>
    Task<IReadOnlyList<RoleGrants>> GetRolesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<RoleMember>> GetMembersAsync(int roleId, CancellationToken cancellationToken);

    /// <summary>Newest first; all roles when <paramref name="roleId"/> is null.</summary>
    Task<IReadOnlyList<RolePermissionChange>> GetHistoryAsync(int? roleId, int take, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction holding the exclusive role-permission lock; commits only on
    /// success. Joins a transaction the caller already started.
    /// </summary>
    Task<OperationResult<T>> ExecuteLockedAsync<T>(Func<Task<OperationResult<T>>> work, CancellationToken cancellationToken)
        where T : class;

    Task GrantAsync(int roleId, int permissionId, CancellationToken cancellationToken);

    Task RevokeAsync(int roleId, int permissionId, CancellationToken cancellationToken);

    void AddHistory(IEnumerable<RolePermissionChange> changes);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
