using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Domain.Configuration;
using Platinum.Leave.Domain.Permissions;

namespace Platinum.Leave.Application.Permissions;

public sealed record PermissionMatrix(IReadOnlyList<LeavePermissionInfo> Permissions, IReadOnlyList<RoleGrants> Roles);

/// <summary>
/// One role's change: <paramref name="Expected"/> is the set of Leave permissions the page showed when it loaded (the
/// concurrency check), <paramref name="Granted"/> the set to save.
/// </summary>
public sealed record RoleGrantChange(int RoleId, IReadOnlyCollection<int> Expected, IReadOnlyCollection<int> Granted);

/// <summary>
/// Leave Permissions (3312): grants and revokes Platinum Leave permissions on EMS roles, while Leave Setup allows it.
/// Only dbo.Sys_RolePermission rows for 3300-3399 change; every change is recorded in dbo.Leave_RolePermissionChange.
/// </summary>
public sealed class LeavePermissionService(
    ILeaveRolePermissionRepository repository,
    ILeaveSetupRepository setup,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string SwitchedOffMessage =
        "Leave permissions can't be maintained in Platinum Leave: switch on \"Allow Leave permissions to be maintained in Platinum Leave\" on Leave Setup first.";

    public const int HistoryLimit = 500;

    public async Task<PermissionMatrix> GetMatrixAsync(CancellationToken cancellationToken) =>
        new(await repository.GetPermissionsAsync(cancellationToken), await repository.GetRolesAsync(cancellationToken));

    public Task<IReadOnlyList<RoleMember>> GetMembersAsync(int roleId, CancellationToken cancellationToken) =>
        repository.GetMembersAsync(roleId, cancellationToken);

    public Task<IReadOnlyList<RolePermissionChange>> GetHistoryAsync(int? roleId, CancellationToken cancellationToken) =>
        repository.GetHistoryAsync(roleId, HistoryLimit, cancellationToken);

    /// <summary>
    /// Saves the changes of several roles at once, all or nothing. Refused when the setting is off (Forbidden), when a
    /// role changed since the page loaded (Conflict), or when it would grant a disabled or unknown permission, grant to
    /// a disabled role, or leave no enabled role holding Leave Permissions (Invalid).
    /// </summary>
    public async Task<OperationResult<PermissionMatrix>> SaveAsync(IReadOnlyList<RoleGrantChange> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);

        if (!await IsSwitchedOnAsync(cancellationToken))
        {
            return OperationResult.Forbidden<PermissionMatrix>(SwitchedOffMessage);
        }

        if (changes.Count == 0)
        {
            return OperationResult.Invalid<PermissionMatrix>("", "There are no changes to save.");
        }

        if (changes.GroupBy(change => change.RoleId).Any(group => group.Count() > 1))
        {
            return OperationResult.Invalid<PermissionMatrix>("", "Each role may appear only once in a save.");
        }

        return await repository.ExecuteLockedAsync(async () =>
        {
            var permissions = (await repository.GetPermissionsAsync(cancellationToken)).ToDictionary(permission => permission.Id);
            var roles = (await repository.GetRolesAsync(cancellationToken)).ToDictionary(role => role.RoleId);

            var errors = new List<FieldError>();
            var plan = new List<(RoleGrants Role, IReadOnlySet<int> Add, IReadOnlySet<int> Remove)>();
            foreach (var change in changes)
            {
                if (!roles.TryGetValue(change.RoleId, out var role))
                {
                    return OperationResult.NotFound<PermissionMatrix>($"Role {change.RoleId} no longer exists; reload the page.");
                }

                if (!role.Granted.SetEquals(change.Expected))
                {
                    return OperationResult.Conflict<PermissionMatrix>(
                        $"The Leave permissions of the role \"{role.Description}\" were changed meanwhile. Reload the page and make your change again.");
                }

                var granted = change.Granted.ToHashSet();
                var add = granted.Except(role.Granted).ToHashSet();
                var remove = role.Granted.Except(granted).ToHashSet();

                foreach (var permissionId in add)
                {
                    if (!permissions.TryGetValue(permissionId, out var permission))
                    {
                        errors.Add(new("", $"Permission {permissionId} is not a Platinum Leave permission."));
                    }
                    else if (!permission.Enabled)
                    {
                        errors.Add(new("", $"{permission.Name} is disabled in EMS and can't be granted."));
                    }
                }

                if (add.Count > 0 && !role.Enabled)
                {
                    errors.Add(new("", $"The role \"{role.Description}\" is disabled in EMS; permissions can't be granted to it."));
                }

                if (add.Count > 0 || remove.Count > 0)
                {
                    plan.Add((role, add, remove));
                }
            }

            var grantedAfter = changes.ToDictionary(change => change.RoleId, change => (IReadOnlySet<int>)change.Granted.ToHashSet());
            bool HoldsMaintenance(RoleGrants role, bool after) =>
                role.Enabled
                && (after && grantedAfter.TryGetValue(role.RoleId, out var granted) ? granted : role.Granted)
                    .Contains(LeavePermissions.PermissionMaintenance);
            if (roles.Values.Any(role => HoldsMaintenance(role, after: false)) && !roles.Values.Any(role => HoldsMaintenance(role, after: true)))
            {
                errors.Add(new("", "At least one enabled role must keep Leave Permissions, or nobody could maintain Leave permissions here any more."));
            }

            if (errors.Count > 0)
            {
                return OperationResult.Invalid<PermissionMatrix>(errors);
            }

            if (plan.Count == 0)
            {
                return OperationResult.Invalid<PermissionMatrix>("", "There are no changes to save.");
            }

            var changeSetId = Guid.NewGuid();
            var userId = currentUser.UserId;
            var now = UtcNowToTheSecond();
            var history = new List<RolePermissionChange>();
            foreach (var (role, add, remove) in plan)
            {
                foreach (var permissionId in add.Order())
                {
                    await repository.GrantAsync(role.RoleId, permissionId, cancellationToken);
                    history.Add(RolePermissionChange.Record(changeSetId, role.RoleId, role.Description, permissionId, RolePermissionChangeType.Granted, userId, now));
                }

                foreach (var permissionId in remove.Order())
                {
                    await repository.RevokeAsync(role.RoleId, permissionId, cancellationToken);
                    history.Add(RolePermissionChange.Record(changeSetId, role.RoleId, role.Description, permissionId, RolePermissionChangeType.Revoked, userId, now));
                }
            }

            repository.AddHistory(history);
            await repository.SaveChangesAsync(cancellationToken);
            return OperationResult.Succeeded(await GetMatrixAsync(cancellationToken));
        }, cancellationToken);
    }

    public async Task<bool> IsSwitchedOnAsync(CancellationToken cancellationToken) =>
        (await setup.GetAsync(cancellationToken))?.AllowPermissionMaintenance ?? LeaveSetupSettings.Default.AllowPermissionMaintenance;

    // The audit column stores whole seconds; truncate so the returned value matches what was persisted.
    private DateTime UtcNowToTheSecond()
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }
}
