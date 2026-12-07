using Platinum.Leave.Api.Auth;
using Platinum.Leave.Application.Abstractions;
using Platinum.Leave.Application.Authorization;
using Platinum.Leave.Application.Configuration;
using Platinum.Leave.Application.Permissions;
using Platinum.Leave.Domain.Permissions;

namespace Platinum.Leave.Api.Endpoints;

/// <summary>
/// Configuration › Leave › Permissions (3312): Platinum Leave permissions on EMS roles. 3312 is only effective while
/// Leave Setup allows permission maintenance, so the whole group is refused (403) while that setting is off.
/// </summary>
internal static class LeavePermissionEndpoints
{
    public static IEndpointRouteBuilder MapLeavePermissionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/leave/permissions").WithTags("Leave Permissions")
            .RequireAuthorization(LeavePolicies.For(LeavePermissions.PermissionMaintenance));

        group.MapGet("", async (LeavePermissionService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(PermissionMatrixResponse.From(await service.GetMatrixAsync(cancellationToken))))
            .WithName("GetLeavePermissions");

        group.MapPut("", async (SaveRolePermissionsRequest request, LeavePermissionService service, CancellationToken cancellationToken) =>
            {
                var result = await service.SaveAsync(
                    (request.Roles ?? []).Select(role => new RoleGrantChange(role.RoleId, role.Expected ?? [], role.Granted ?? [])).ToList(),
                    cancellationToken);
                if (result.Status == OperationStatus.Succeeded)
                {
                    CachedUserPermissions.ForgetAll();
                }

                return LeaveCaptureEndpoints.ToResult(result, PermissionMatrixResponse.From);
            })
            .WithName("SaveLeavePermissions");

        group.MapGet("/roles/{roleId:int}/users", async (int roleId, LeavePermissionService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetMembersAsync(roleId, cancellationToken)))
            .WithName("GetLeavePermissionRoleUsers");

        group.MapGet("/history", async (int? roleId, LeavePermissionService service, IUserDirectory users, CancellationToken cancellationToken) =>
            {
                var history = await service.GetHistoryAsync(roleId, cancellationToken);
                var names = await users.GetDisplayNamesAsync(history.Select(change => change.ChangedBy).Distinct(), cancellationToken);
                return TypedResults.Ok(history.Select(change => new RolePermissionChangeView(
                        change.Id,
                        change.RoleId,
                        change.RoleDescription,
                        change.PermissionId,
                        change.ChangeType,
                        change.ChangedBy,
                        names.GetValueOrDefault(change.ChangedBy),
                        change.ChangedDate))
                    .ToList());
            })
            .WithName("GetLeavePermissionHistory");

        return endpoints;
    }
}

/// <param name="Expected">The role's Leave permissions as the page loaded them (the concurrency check).</param>
/// <param name="Granted">The role's Leave permissions to save.</param>
internal sealed record RoleGrantsRequest(int RoleId, IReadOnlyList<int>? Expected, IReadOnlyList<int>? Granted);

internal sealed record SaveRolePermissionsRequest(IReadOnlyList<RoleGrantsRequest>? Roles);

internal sealed record RoleGrantsView(int RoleId, string Description, bool Enabled, int UserCount, IReadOnlyList<int> Granted);

internal sealed record PermissionMatrixResponse(IReadOnlyList<LeavePermissionInfo> Permissions, IReadOnlyList<RoleGrantsView> Roles)
{
    public static PermissionMatrixResponse From(PermissionMatrix matrix) => new(
        matrix.Permissions,
        matrix.Roles.Select(role => new RoleGrantsView(role.RoleId, role.Description, role.Enabled, role.UserCount, [.. role.Granted.Order()])).ToList());
}

internal sealed record RolePermissionChangeView(
    long Id,
    int RoleId,
    string RoleDescription,
    int PermissionId,
    RolePermissionChangeType ChangeType,
    int ChangedBy,
    string? ChangedByName,
    DateTime ChangedDate);
