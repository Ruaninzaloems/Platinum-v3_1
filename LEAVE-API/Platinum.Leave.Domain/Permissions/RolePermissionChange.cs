namespace Platinum.Leave.Domain.Permissions;

public enum RolePermissionChangeType : byte
{
    Granted = 1,
    Revoked = 2,
}

/// <summary>
/// dbo.Leave_RolePermissionChange (script 16): one Platinum Leave permission granted to or revoked from an EMS role by
/// Platinum Leave. EMS audits its own role changes in the EMS audit database, which Leave never touches. The role
/// description is a snapshot, because roles belong to EMS.
/// </summary>
public sealed class RolePermissionChange
{
    private RolePermissionChange()
    {
    }

    public long Id { get; private set; }

    /// <summary>Groups the rows of one save.</summary>
    public Guid ChangeSetId { get; private set; }

    /// <summary>dbo.Sys_RoleName.Role_ID.</summary>
    public int RoleId { get; private set; }

    public string RoleDescription { get; private set; } = string.Empty;

    /// <summary>dbo.Sys_Permission.Permission_ID (3300-3399).</summary>
    public int PermissionId { get; private set; }

    public RolePermissionChangeType ChangeType { get; private set; }

    /// <summary>User_UserDetail.User_ID.</summary>
    public int ChangedBy { get; private set; }

    public DateTime ChangedDate { get; private set; }

    public static RolePermissionChange Record(
        Guid changeSetId,
        int roleId,
        string roleDescription,
        int permissionId,
        RolePermissionChangeType changeType,
        int changedBy,
        DateTime utcNow)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(changedBy);

        return new RolePermissionChange
        {
            ChangeSetId = changeSetId,
            RoleId = roleId,
            RoleDescription = roleDescription.Length > 50 ? roleDescription[..50] : roleDescription,
            PermissionId = permissionId,
            ChangeType = changeType,
            ChangedBy = changedBy,
            ChangedDate = utcNow,
        };
    }
}
