using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Assets.SecurityMaintenance;

public sealed class SecurityMaintenanceException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record SecurityMembershipLink(
    int RoleId, int? DelegatedByUserId, DateTime? DelegationStart,
    DateTime? DelegationExpiry, bool RoleExists);

public sealed record SecurityPermissionLink(int PermissionId, int? ModuleId, bool? Enabled);

public sealed record RolePermissionChanges(int[] RemovePermissionIds, int[] AddPermissionIds);

public static class SecurityMaintenanceRules
{
    public static int[] EditableDirectRoleIds(IEnumerable<SecurityMembershipLink> memberships) =>
        memberships.Where(link => link.RoleExists && link.DelegatedByUserId is null &&
                                  link.DelegationStart is null && link.DelegationExpiry is null)
            .Select(link => link.RoleId).Distinct().Order().ToArray();

    public static int RetainedMembershipCount(IEnumerable<SecurityMembershipLink> memberships)
    {
        var links = memberships.ToArray();
        return links.Length - EditableDirectRoleIds(links).Length;
    }

    public static string CreateUserVersion(int id, string username, string firstName, string lastName,
        string? email, string? phone, string? company, bool enabled, int? departmentId,
        IEnumerable<SecurityMembershipLink> memberships)
    {
        var links = memberships.OrderBy(link => link.RoleId).Select(link => new
        {
            link.RoleId, link.DelegatedByUserId, link.DelegationStart, link.DelegationExpiry,
            link.RoleExists
        }).ToArray();
        return HashVersion(new
        {
            Id = id, Username = username, FirstName = firstName, LastName = lastName,
            Email = email, Phone = phone, Company = company, Enabled = enabled,
            DepartmentId = departmentId, Links = links
        });
    }

    public static SecurityPermissionLink[] ClassifyRolePermissionLinks(
        IEnumerable<int> linkedIds,
        IReadOnlyCollection<(int Id, int ModuleId, bool Enabled)> catalogue)
    {
        var byId = catalogue.ToDictionary(permission => permission.Id);
        return linkedIds.Order().Select(id => byId.TryGetValue(id, out var permission)
            ? new SecurityPermissionLink(id, permission.ModuleId, permission.Enabled)
            : new SecurityPermissionLink(id, null, null)).ToArray();
    }

    public static string CreateRoleVersion(int id, string description, bool enabled,
        IEnumerable<SecurityPermissionLink> permissionLinks)
    {
        var links = permissionLinks.OrderBy(link => link.PermissionId).Select(link => new
        {
            link.PermissionId, link.ModuleId, link.Enabled
        }).ToArray();
        return HashVersion(new { Id = id, Description = description, Enabled = enabled, Links = links });
    }

    public static int[] EditableAssetPermissionIds(IEnumerable<SecurityPermissionLink> permissionLinks) =>
        permissionLinks.Where(link => link.ModuleId == 8 && link.Enabled == true)
            .Select(link => link.PermissionId).Distinct().Order().ToArray();

    public static int RetainedRolePermissionCount(IEnumerable<SecurityPermissionLink> permissionLinks)
    {
        var links = permissionLinks.ToArray();
        return links.Length - EditableAssetPermissionIds(links).Length;
    }

    public static RolePermissionChanges GetRolePermissionChanges(
        IEnumerable<SecurityPermissionLink> existingLinks, IEnumerable<int> requestedIds)
    {
        var existing = existingLinks.ToArray();
        var requested = requestedIds.ToHashSet();
        var existingIds = existing.Select(link => link.PermissionId).ToHashSet();
        var removals = EditableAssetPermissionIds(existing).Where(id => !requested.Contains(id)).Order().ToArray();
        var additions = requested.Except(existingIds).Order().ToArray();
        return new RolePermissionChanges(removals, additions);
    }

    public static void ValidatePermissionAssignments(
        IReadOnlyCollection<int> requestedIds,
        IReadOnlyCollection<(int Id, int ModuleId, bool Enabled)> available,
        IReadOnlySet<int> previouslyLinkedAssetIds)
    {
        var byId = available.ToDictionary(permission => permission.Id);
        if (requestedIds.Any(id => !byId.ContainsKey(id)))
            throw new SecurityMaintenanceException(400, "One or more selected permissions do not exist.");

        if (requestedIds.Any(id =>
        {
            var permission = byId[id];
            return permission.ModuleId != 8 ||
                   (!permission.Enabled && !previouslyLinkedAssetIds.Contains(id));
        }))
            throw new SecurityMaintenanceException(400,
                "Only enabled asset (ModuleID 8) permissions can be newly assigned.");
    }

    public static void ValidateUserRequest(UserSaveRequest request, bool update)
    {
        var username = request.Username?.Trim();
        var firstName = request.FirstName?.Trim();
        var lastName = request.LastName?.Trim();
        if (string.IsNullOrWhiteSpace(username) || username.Length > 100)
            throw Invalid("Username is required and must be at most 100 characters.");
        if (string.IsNullOrWhiteSpace(firstName) || firstName.Length > 100)
            throw Invalid("First name is required and must be at most 100 characters.");
        if (string.IsNullOrWhiteSpace(lastName) || lastName.Length > 100)
            throw Invalid("Last name is required and must be at most 100 characters.");
        if (!ValidLength(request.Email, 100) || !ValidLength(request.Phone, 50) || !ValidLength(request.Company, 100))
            throw Invalid("Email, phone or company exceeds its supported length.");
        if (request.DepartmentId is <= 0)
            throw Invalid("Department ID must be a positive number.");
        if (request.RoleIds is null || request.RoleIds.Any(id => id <= 0))
            throw Invalid("Role IDs must be a list of positive numbers.");
        if (request.RoleIds.Distinct().Count() != request.RoleIds.Length)
            throw Invalid("Role IDs must not contain duplicates.");
        if (update)
        {
            if (request.PasswordProvided || request.ConfirmPasswordProvided)
                throw Invalid("Password changes are not supported by user editing.");
            if (string.IsNullOrWhiteSpace(request.Version))
                throw Invalid("A current version is required to save this user.");
        }
        else
        {
            if (string.IsNullOrEmpty(request.Password) || request.Password.Length > 4096)
                throw Invalid("An initial password is required.");
            if (!string.Equals(request.Password, request.ConfirmPassword, StringComparison.Ordinal))
                throw Invalid("Password confirmation does not match.");
        }
    }

    public static void ValidateRoleRequest(RoleSaveRequest request, bool update)
    {
        var description = request.Description?.Trim();
        if (string.IsNullOrWhiteSpace(description) || description.Length > 50)
            throw Invalid("Role description is required and must be at most 50 characters.");
        if (request.PermissionIds is null || request.PermissionIds.Any(id => id <= 0))
            throw Invalid("Permission IDs must be a list of positive numbers.");
        if (request.PermissionIds.Distinct().Count() != request.PermissionIds.Length)
            throw Invalid("Permission IDs must not contain duplicates.");
        if (update && string.IsNullOrWhiteSpace(request.Version))
            throw Invalid("A current version is required to save this role.");
    }

    private static bool ValidLength(string? value, int length) => value is null || value.Length <= length;

    private static SecurityMaintenanceException Invalid(string message) => new(400, message);

    private static string HashVersion(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}

public sealed class UserSaveRequest
{
    public string? Username { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Company { get; set; }
    public bool Enabled { get; set; }
    public int? DepartmentId { get; set; }
    public int[]? RoleIds { get; set; }
    public string? Version { get; set; }
    private string? _password;
    private string? _confirmPassword;

    public string? Password
    {
        get => _password;
        set { PasswordProvided = true; _password = value; }
    }

    public string? ConfirmPassword
    {
        get => _confirmPassword;
        set { ConfirmPasswordProvided = true; _confirmPassword = value; }
    }

    [JsonIgnore]
    public bool PasswordProvided { get; private set; }

    [JsonIgnore]
    public bool ConfirmPasswordProvided { get; private set; }
}

public sealed class RoleSaveRequest
{
    public string? Description { get; set; }
    public bool Enabled { get; set; }
    public int[]? PermissionIds { get; set; }
    public string? Version { get; set; }
}

public class UserListItem
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Company { get; set; }
    public bool Enabled { get; set; }
    public int RoleCount { get; set; }
}

public sealed class UserDetail : UserListItem
{
    public int? DepartmentId { get; set; }
    public int[] RoleIds { get; set; } = [];
    public int RetainedMembershipCount { get; set; }
    public string Version { get; set; } = "";
}

public class RoleListItem
{
    public int Id { get; set; }
    public string Description { get; set; } = "";
    public bool Enabled { get; set; }
    public int PermissionCount { get; set; }
}

public sealed class RoleChoice
{
    public int Id { get; set; }
    public string Description { get; set; } = "";
    public bool Enabled { get; set; }
}

public sealed class RoleDetail : RoleListItem
{
    public int[] PermissionIds { get; set; } = [];
    public int RetainedPermissionCount { get; set; }
    public string Version { get; set; } = "";
}

public sealed class PermissionOption
{
    public int Id { get; set; }
    public int ModuleId { get; set; }
    public string? Area { get; set; }
    public string? Page { get; set; }
    public string? Level { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public int? DisplayOrder { get; set; }
    public bool Enabled { get; set; }
}

public sealed class DepartmentOption
{
    public int Id { get; set; }
    public string Description { get; set; } = "";
    public bool Enabled { get; set; }
}